# One wrong number

Type a long number often enough and you’ll get a digit wrong. So the last digit is a trick: it’s worked out from all the others, and if you slip, it stops adding up. Usually. This shows which numbers let you down.

![A shipping container hanging from a crane. A digit in its number gets changed, and it’s stopped, or it gets away](docs/images/wrong.webp)

**Try it:** download [`wrong/index.html`](wrong/index.html) and open it. It’s one file and works offline.

Change a digit or swap two, on a shipping container, a barcode or a bank card, and see if anyone notices. The scores come from a C# program that took a million numbers of each kind and made every slip there is in the last seven places.

| | One digit wrong | Two swapped |
| --- | --- | --- |
| Shipping container | misses 1 in 64 | misses 1 in 54 |
| Air cargo | misses 1 in 18 | misses 1 in 18 |
| Shop barcode | **misses none** | misses 1 in 9 |
| Bank card | **misses none** | misses 1 in 45 |
| Old book number | **misses none** | **misses none**, but it sometimes needs an X |
| Damm’s table, from 2004 | **misses none** | **misses none** |

So if you ever hand out ticket or member numbers, use the last one. The page shows how it works.

## Freight talk

The other half reads the messages shipping companies send each other, which look like `LOC+9+YYC::3'`. It’s a C# and SQL Server app that says what each line means, checks it, and keeps it safely.

![A freight message on the left, what one line means in the middle, and the checks it passed on the right](docs/images/message.webp)

- **It shows you what’s wrong, and where.** A bad line count, a made-up airport or a message cut off halfway goes on hold, and nothing ships.
- **Sending it twice is fine.** The same message sent 24 times at once was kept once. The same shipment written two different ways still counted once.
- **The database was really killed partway.** Finished work was still there, half-done work was undone, and trying again kept the message once.
- **A second program checks it.** Python reads the same messages its own way, and everything has to match what’s in the database.

![A message with the wrong number of lines, on hold, with the line that’s wrong picked out](docs/images/hold.webp)

The shipments are made up. The 86,402 airports are real, from [OurAirports](https://ourairports.com/data/).

## Run it

You need Docker, Python 3.13 and .NET SDK 10.0.404. Starting the database accepts Microsoft’s licence for SQL Server Developer, which is free for development and testing.

```sh
python scripts/lab.py start
python scripts/lab.py init
python scripts/lab.py serve
```

Then open http://127.0.0.1:8817. If you don’t have that SDK, `python scripts/bootstrap_dotnet.py` downloads it into `.runtime`.

To count the slips again, which takes about 20 seconds: `dotnet run -c Release --project src/Freight.Tool -- slips`

<details>
<summary><b>Good to know</b></summary>

- A check digit that adds up doesn’t mean a number is real, only that it could be.
- The numbers on the page are made up, apart from a few published examples in the tests.
- It reads one strict kind of message, for sending freight by air (IFTMIN, version D.01B). It isn’t a translator for every kind, and no carrier has approved it.
- Being on the airport list doesn’t mean an airport takes freight.
- It was tested on one computer. Killing the database isn’t the same as cutting the power.
- More: [how it’s built](docs/ARCHITECTURE.md), [the rules for messages](docs/PROTOCOL.md), [how to run it](docs/RUNBOOK.md), [what it guards against](docs/THREAT-MODEL.md), [where everything’s from](docs/PROVENANCE.md).

</details>

## Checking it

```sh
dotnet test tests/Freight.Tests
node --test wrong/digits.test.js
python scripts/verify_evidence.py
python scripts/validate.py
```

The last one needs Docker, and tries everything for real. The check digits are written in C# and again in JavaScript, and both have to agree.

Code: [MIT](LICENSE). Airports: public domain. Fonts are under the SIL Open Font License.
