"""Pay2S regressions on the current source + a disposable PostgreSQL database.

Run from repo root: python backend/tests/run_pay2s.py
Uses fake HttpClient/IPN bodies, never calls Pay2S or prints credentials. The normal DB is read for schema only.
"""
import json
import os
import pathlib
import re
import subprocess
import uuid

ROOT = pathlib.Path(__file__).resolve().parents[2]
database = "smartrent_audit_" + uuid.uuid4().hex[:12]
assert re.fullmatch(r"smartrent_audit_[a-f0-9]{12}", database)
connection = os.environ.get("ConnectionStrings__SmartRent")
if not connection:
    private_file = pathlib.Path(os.environ["APPDATA"]) / "Microsoft/UserSecrets/smartrent-api/secrets.json"
    connection = json.loads(private_file.read_text(encoding="utf-8-sig"))["ConnectionStrings:SmartRent"]
isolated = re.sub(r"(?i)Database=[^;]+", "Database=" + database, connection)
if isolated == connection or database not in isolated:
    raise SystemExit("Cannot isolate database connection.")


def docker(*args, data=None):
    result = subprocess.run(["docker", "compose", "exec", "-T", "db", *args], input=data, capture_output=True, cwd=ROOT)
    if result.returncode:
        raise RuntimeError(result.stderr.decode("utf-8", errors="replace"))
    return result.stdout


def psql(content):
    return docker("psql", "-U", "postgres", "-d", database, "-v", "ON_ERROR_STOP=1", "-At", data=content)


subprocess.run(["dotnet", "build", "backend/SmartRent.sln", "--no-restore", "-p:UseAppHost=false"], cwd=ROOT, check=True)
schema = docker("pg_dump", "-U", "postgres", "-d", "smartrent", "--schema-only", "--no-owner")
migration = (ROOT / "database" / "18_payment_gateway.sql").read_bytes()
created = False
try:
    docker("createdb", "-U", "postgres", database)
    created = True
    psql(schema)
    # Chạy migration 18 hai lần trên bản sao schema hiện tại để chắc chắn chạy lại an toàn và không còn bảng của cổng cũ.
    psql(migration)
    psql(migration)
    for name in ["03_seed.sql", "05_demo.sql"]:
        psql((ROOT / "database" / name).read_bytes())
    tables = psql(b"select string_agg(table_name,',' order by table_name) from information_schema.tables "
                  b"where table_schema='smartrent' and table_name like any(array['gateway_%','apipay_%'])").decode().strip()
    assert tables == "gateway_events,gateway_orders", tables
    env = dict(os.environ, SMARTRENT_PAY2S_TEST_CONNECTION=isolated)
    subprocess.run(["dotnet", "test", "backend/tests/SmartRent.Api.Tests", "--no-build", "--filter", "FullyQualifiedName~Pay2S"], cwd=ROOT, env=env, check=True)
    subprocess.run([os.sys.executable, "backend/tests/pay2s_http.py"], cwd=ROOT, env=env, check=True)
finally:
    if created:
        docker("dropdb", "-U", "postgres", "--force", database)
