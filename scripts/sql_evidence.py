"""Read evidence through sqlcmd in this lab's ownership-checked container."""
from __future__ import annotations
import json
import os
import subprocess
from decimal import Decimal
from pathlib import Path
import lab


def query(statement: str, *, decimals: bool = False, database: str = "FreightLab"):
    config = lab.settings()
    lab.verify_owned(config)
    env = dict(os.environ)
    env["SQLCMDPASSWORD"] = config["admin_connection"].split("Password=", 1)[1]
    command = ["docker", "exec", "-i", "-e", "SQLCMDPASSWORD", config["container"],
               "/opt/mssql-tools18/bin/sqlcmd", "-S", "localhost", "-U", "sa", "-C",
               "-d", database, "-y", "0", "-w", "65535", "-b", "-f", "65001"]
    result = subprocess.run(command, input="SET NOCOUNT ON;\n" + statement + "\nGO\n",
                            env=env, text=True, encoding="utf-8", capture_output=True, timeout=30)
    if result.returncode:
        raise RuntimeError("sqlcmd failed: " + result.stdout[:1000] + result.stderr[:1000])
    lines = result.stdout.splitlines()
    # -y 0 avoids nvarchar(max) truncation and is incompatible with -h -1.
    # The one FOR JSON result starts at '['; discard only sqlcmd's column heading.
    start = next((i for i, line in enumerate(lines) if line.lstrip().startswith("[")), None)
    if start is None:
        raise RuntimeError("Expected one FOR JSON result from sqlcmd")
    wire = "".join(lines[start:]).strip()
    return json.loads(wire or "[]", parse_float=Decimal if decimals else float)


def snapshot() -> dict:
    return {name: query("SELECT * FROM dbo." + name + " ORDER BY " + key + " FOR JSON PATH, INCLUDE_NULL_VALUES")
            for name, key in [("ReferenceVersion", "Singleton"), ("Interchanges", "Id"),
                              ("Shipments", "InterchangeId,Ordinal"), ("Goods", "ShipmentId,Ordinal"),
                              ("Receipts", "Id"), ("Audit", "Sequence")]}


def write_json(path: Path, value) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
