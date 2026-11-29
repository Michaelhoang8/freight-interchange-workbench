"""Own one disposable SQL Server Developer container; never touch unrelated Docker resources."""
from __future__ import annotations
import argparse
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import time

ROOT = Path(__file__).resolve().parents[1]
RUNTIME = ROOT / ".runtime"
CONFIG = RUNTIME / "lab.json"
IMAGE = "mcr.microsoft.com/mssql/server@sha256:05644dad1266ca3d445d1e8f6d2ebb9a6a03df9a39376e0f7b48917356dca9d9"
LABEL = "portfolio.freight-interchange-workbench"


def docker(*args: str, check: bool = True) -> subprocess.CompletedProcess[str]:
    return subprocess.run(["docker", *args], text=True, capture_output=True, check=check)


def settings() -> dict:
    return json.loads(CONFIG.read_text(encoding="utf-8"))


def verify_owned(config: dict) -> dict:
    record = json.loads(docker("inspect", config["container"]).stdout)[0]
    if record["Config"].get("Labels", {}).get(LABEL) != config["owner"]:
        raise RuntimeError("Container ownership label differs; refusing to operate")
    return record


def environment(config: dict | None = None) -> dict[str, str]:
    config = config or settings()
    env = dict(os.environ)
    env.update(FREIGHT_CONNECTION=config["connection"], FREIGHT_ADMIN_CONNECTION=config["admin_connection"],
               FREIGHT_APP_PASSWORD=config["app_password"], FREIGHT_ROOT=str(ROOT),
               DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1", ASPNETCORE_ENVIRONMENT="LocalLab")
    return env


def dotnet() -> str:
    local = RUNTIME / "dotnet" / ("dotnet.exe" if os.name == "nt" else "dotnet")
    return str(local) if local.exists() else "dotnet"


def start() -> dict:
    RUNTIME.mkdir(exist_ok=True)
    if CONFIG.exists():
        config = settings()
        record = verify_owned(config)
        if not record["State"]["Running"]:
            docker("start", config["container"])
        return config
    owner = secrets.token_hex(5)
    container, volume = "freight-interchange-sql-" + owner, "freight-interchange-data-" + owner
    admin_password = "Lab-A7!" + secrets.token_urlsafe(24)
    app_password = "App-B8!" + secrets.token_urlsafe(24)
    env_file = RUNTIME / "sql.env"
    env_file.write_text("ACCEPT_EULA=Y\nMSSQL_PID=Developer\nMSSQL_MEMORY_LIMIT_MB=2048\nMSSQL_SA_PASSWORD=" + admin_password + "\n", encoding="utf-8")
    docker("volume", "create", "--label", LABEL + "=" + owner, volume)
    # Docker's empty HostPort allocates again on restart. Pin an available loopback
    # port so the existing application connection string survives the failure drill.
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        port = probe.getsockname()[1]
    docker("run", "-d", "--name", container, "--label", LABEL + "=" + owner,
           "--memory", "3g", "--cpus", "2", "--env-file", str(env_file),
           "-p", f"127.0.0.1:{port}:1433", "-v", volume + ":/var/opt/mssql", IMAGE)
    record = json.loads(docker("inspect", container).stdout)[0]
    port = int(record["NetworkSettings"]["Ports"]["1433/tcp"][0]["HostPort"])
    common = f"Server=127.0.0.1,{port};Encrypt=True;TrustServerCertificate=True;Connect Timeout=3;"
    config = {"container": container, "volume": volume, "owner": owner, "port": port, "image": IMAGE,
              "admin_connection": common + "Database=master;User ID=sa;Password=" + admin_password,
              "connection": common + "Database=FreightLab;User ID=FreightApp;Password=" + app_password,
              "app_password": app_password}
    CONFIG.write_text(json.dumps(config, indent=2) + "\n", encoding="utf-8")
    return config


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("command", choices=["start", "status", "stop", "remove", "init", "serve", "test"])
    args = parser.parse_args()
    config = start() if args.command == "start" else settings()
    record = verify_owned(config)
    if args.command in {"start", "status"}:
        print(json.dumps({"container": config["container"], "running": record["State"]["Running"], "port": config["port"]}))
    elif args.command == "stop":
        docker("stop", "-t", "15", config["container"])
        print("Owned SQL Server container stopped; volume retained.")
    elif args.command == "remove":
        volume = json.loads(docker("volume", "inspect", config["volume"]).stdout)[0]
        if volume.get("Labels", {}).get(LABEL) != config["owner"]:
            raise RuntimeError("Volume ownership label differs; refusing to remove")
        docker("rm", "-f", config["container"])
        docker("volume", "rm", config["volume"])
        CONFIG.unlink()
        (RUNTIME / "sql.env").unlink(missing_ok=True)
        print("Owned disposable container and volume removed.")
    else:
        if args.command == "init":
            from sql_evidence import query
            deadline = time.monotonic() + 120
            while True:
                try:
                    query("SELECT 1 AS ready FOR JSON PATH", database="master")
                    break
                except (RuntimeError, subprocess.TimeoutExpired):
                    if time.monotonic() >= deadline:
                        raise RuntimeError("SQL Server did not become ready within 120 seconds")
                    time.sleep(1)
        command = [dotnet(), "run", "--project", "src/Freight.Tool", "--", "init"] if args.command == "init" else (
            [dotnet(), "run", "--project", "src/Freight.Web"] if args.command == "serve" else
            [dotnet(), "test", "tests/Freight.IntegrationTests", "--logger", "console;verbosity=normal"])
        raise SystemExit(subprocess.run(command, cwd=ROOT, env=environment(config)).returncode)


if __name__ == "__main__":
    main()
