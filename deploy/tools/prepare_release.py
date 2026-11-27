"""Prepare source + database/uploads snapshots in a private folder outside Git.

The server SSH password and ApiPay secrets are never part of these source/data archives.
"""
import datetime
import hashlib
import json
import os
import pathlib
import subprocess
import tarfile

ROOT = pathlib.Path(__file__).resolve().parents[2]
PRIVATE = pathlib.Path(os.environ["LOCALAPPDATA"]) / "SmartRent/deploy"
PRIVATE.mkdir(parents=True, exist_ok=True)
release = datetime.datetime.now(datetime.timezone.utc).strftime("%Y%m%dT%H%M%SZ")
source = PRIVATE / ("source-" + release + ".tar.gz")
paths = subprocess.check_output(["git", "ls-files", "-c", "-o", "--exclude-standard", "-z"], cwd=ROOT).decode().split("\0")
selected = []
for name in sorted(set(paths)):
    p = pathlib.PurePosixPath(name)
    if not name or not (ROOT / name).is_file():
        continue
    if any(part.startswith(".env") or part in {"App_Data", ".git", ".vs", ".vscode", ".claude", "node_modules", "bin", "obj", "dist"} for part in p.parts):
        continue
    if p.suffix.lower() in {".clixml", ".dump", ".log"}:
        continue
    if p.name == "appsettings.Development.json":
        continue
    selected.append(name)
with tarfile.open(source, "w:gz") as archive:
    for name in selected:
        archive.add(ROOT / name, arcname=name, recursive=False)
print(f"Source archive: {len(selected)} files, {source.stat().st_size // 1024} KiB; no local env files.")
database = PRIVATE / ("database-" + release + ".dump")
with database.open("wb") as output:
    result = subprocess.run(["docker", "compose", "exec", "-T", "db", "pg_dump", "-U", "postgres", "-d", "smartrent", "-Fc",
                             "--exclude-table-data=smartrent.auth_tokens"], cwd=ROOT, stdout=output, stderr=subprocess.PIPE)
if result.returncode:
    raise SystemExit("Database snapshot failed; no transfer was made.")
uploads = PRIVATE / ("uploads-" + release + ".tar.gz")
folder = ROOT / "backend/src/SmartRent.Api/App_Data/ticket-files"
with tarfile.open(uploads, "w:gz") as archive:
    archive.add(folder, arcname="ticket-files")
manifest = dict(release=release, source=str(source), database=str(database), uploads=str(uploads),
                checksums={p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in (source, database, uploads)})
(PRIVATE / "release.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
print("Database snapshot excludes active sessions; uploads snapshot includes physical files.")
print("Private release manifest saved outside Git.")
