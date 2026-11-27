"""Load the optional local demo into PostgreSQL without resetting existing data.

Run from the repository root: python database/tools/load_large_demo.py
Only Python's standard library and the project's Docker Compose database are needed.
"""
import base64
import concurrent.futures
import datetime
import hashlib
import getpass
import json
import os
import pathlib
import shutil
import struct
import subprocess
import sys

sys.stdout.reconfigure(encoding="utf-8")
ROOT = pathlib.Path(__file__).resolve().parents[2]
DATASET = "smartrent-large-demo-v1:"
DEMO_PASSWORD = os.environ.get("SMARTRENT_DEMO_PASSWORD") or getpass.getpass("Password for the local demo accounts: ")
if not DEMO_PASSWORD:
    raise SystemExit("A demo password is required.")
ASSET = ROOT / "database/demo-assets/hop-dong-minh-hoa.pdf"
STORE = ROOT / "backend/src/SmartRent.Api/App_Data"


def docker(*args, data=None):
    result = subprocess.run(["docker", "compose", "exec", "-T", "db", *args], cwd=ROOT,
                            input=data, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    if result.returncode:
        # SQL errors can include row details; keep diagnostics private instead of printing passwords/hashes.
        folder = STORE / "maintenance"
        folder.mkdir(parents=True, exist_ok=True)
        (folder / "large-demo-error.log").write_bytes(result.stderr)
        raise SystemExit("Database command failed; transaction rolled back. See App_Data/maintenance/large-demo-error.log.")
    return result.stdout


def password_hash(_):
    # ASP.NET Identity V3: marker=1, PRF=2 (HMAC-SHA512), 100000 rounds, 16-byte random salt, 32-byte subkey.
    salt = os.urandom(16)
    key = hashlib.pbkdf2_hmac("sha512", DEMO_PASSWORD.encode(), salt, 100000, dklen=32)
    return base64.b64encode(b"\x01" + struct.pack(">III", 2, 100000, len(salt)) + salt + key).decode()


def totals():
    return json.loads(docker("psql", "-U", "postgres", "-d", "smartrent", "-At", "-c", """
      select jsonb_build_object('properties',(select count(*) from smartrent.properties),
        'rooms',(select count(*) from smartrent.rooms),'customers',(select count(*) from smartrent.users where role='user'),
        'contracts',(select count(*) from smartrent.contracts),'invoices',(select count(*) from smartrent.invoices),
        'tickets',(select count(*) from smartrent.tickets))::text
    """).decode())


if not ASSET.is_file() or not ASSET.read_bytes().startswith(b"%PDF-"):
    raise SystemExit("Missing demo PDF asset. Restore database/demo-assets/hop-dong-minh-hoa.pdf from the source.")
before = totals()
folder = STORE / "maintenance"
folder.mkdir(parents=True, exist_ok=True)
backup = folder / ("before_large_demo_" + datetime.datetime.now().strftime("%Y%m%d_%H%M%S_%f") + ".dump")
backup.write_bytes(docker("pg_dump", "-U", "postgres", "-d", "smartrent", "-Fc"))
print("Database backup saved in ignored App_Data/maintenance folder.", flush=True)

reference = json.loads((ROOT / "backend/src/SmartRent.Api/Data/Reference/vietnam-addresses.json").read_text(encoding="utf-8-sig"))
# Use the same administrative catalog as the application's dropdowns, including the new wards.
province = next(p for p in reference["provinces"] if p["code"] == "79")
streets = ["Đường Minh Họa", "Đường Dữ Liệu Mẫu", "Đường Kiểm Thử", "Đường Trải Nghiệm", "Đường SmartRent"]
addresses = [dict(provinceCode=province["code"], province=province["name"], wardCode=w["code"], locality=w["name"],
                  houseNumber=str(100 + i * 12), street=streets[i % len(streets)],
                  line=f"{100 + i * 12} {streets[i % len(streets)]}")
             for i, w in enumerate(province["wards"][:10])]
print("Preparing 300 customer password hashes and consistent rental data...", flush=True)
with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
    hashes = list(pool.map(password_hash, range(300)))
asset_bytes = ASSET.read_bytes()
key = hashlib.md5((DATASET + "file:1").encode()).hexdigest()
destination = STORE / "ticket-files" / key
destination.parent.mkdir(parents=True, exist_ok=True)
if destination.exists() and destination.read_bytes() != asset_bytes:
    raise SystemExit("Demo storage key already contains a different file; nothing will be overwritten.")
shutil.copyfile(ASSET, destination)
config = dict(passwordHashes=hashes, addresses=addresses, fileBytes=len(asset_bytes),
              fileSha256=hashlib.sha256(asset_bytes).hexdigest().upper())
payload = json.dumps(config, ensure_ascii=False).replace("'", "''")
sql = "BEGIN; SET LOCAL search_path=smartrent,public; SET LOCAL lock_timeout='5s';\n"
sql += "CREATE TEMP TABLE demo_seed_config(payload jsonb) ON COMMIT DROP;\n"
sql += "INSERT INTO demo_seed_config VALUES ('" + payload + "'::jsonb);\n"
sql += (ROOT / "database/demo_large.sql").read_text(encoding="utf-8-sig")
docker("psql", "-U", "postgres", "-d", "smartrent", "-v", "ON_ERROR_STOP=1", "-q", data=sql.encode())
after = totals()
delta = {k: after[k] - before[k] for k in before}
expected = dict(properties=10, rooms=50, customers=300, contracts=30, invoices=80, tickets=30)
if delta != expected and any(delta.values()):
    raise SystemExit("Unexpected inserted counts; inspect the local database and backup.")
print("Inserted: " + json.dumps(delta, ensure_ascii=False))
print("Current totals: " + json.dumps(after, ensure_ascii=False))
print("Demo login: demo001@smartrent.example.test")
print("Only demo cash ledger entries were inserted; no payment gateway orders, bank transactions or email messages were sent.")
