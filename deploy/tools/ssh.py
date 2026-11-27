"""SSH/SFTP transport. Password only comes from the caller's process environment.

Host keys are pinned on first use in a private per-user known_hosts file outside Git.
Install transport dependency with: python -m pip install paramiko
"""
import argparse
import base64
import hashlib
import os
import pathlib
import sys

import paramiko

sys.stdout.reconfigure(encoding="utf-8", errors="replace")
parser = argparse.ArgumentParser()
parser.add_argument("--host", required=True)
parser.add_argument("--user", default="root")
parser.add_argument("--command")
parser.add_argument("--command-base64")
parser.add_argument("--command-file")
parser.add_argument("--put", nargs=2, metavar=("LOCAL", "REMOTE"))
parser.add_argument("--get", nargs=2, metavar=("REMOTE", "LOCAL"))
args = parser.parse_args()
private = pathlib.Path(os.environ.get("LOCALAPPDATA", pathlib.Path.home())) / "SmartRent/deploy"
private.mkdir(parents=True, exist_ok=True)
known = private / "known_hosts"
client = paramiko.SSHClient()
client.load_system_host_keys()
if known.is_file():
    client.load_host_keys(str(known))
client.set_missing_host_key_policy(paramiko.AutoAddPolicy())
try:
    client.connect(args.host, username=args.user, password=os.environ.pop("SMARTRENT_VPS_PASSWORD"),
                   look_for_keys=False, allow_agent=False, timeout=20, banner_timeout=20, auth_timeout=20)
    client.save_host_keys(str(known))
    if args.put or args.get:
        with client.open_sftp() as sftp:
            if args.put:
                sftp.put(*args.put)
                sftp.chmod(args.put[1], 0o600)
                print("SFTP upload completed.")
            if args.get:
                sftp.get(*args.get)
                print("SFTP download completed.")
    command = pathlib.Path(args.command_file).read_text(encoding="utf-8-sig") if args.command_file else (
        base64.b64decode(args.command_base64).decode("utf-8") if args.command_base64 else args.command)
    if command:
        command = command.replace("\r\n", "\n")
        channel = client.get_transport().open_session()
        channel.exec_command(command)
        import select
        while not channel.exit_status_ready() or channel.recv_ready() or channel.recv_stderr_ready():
            select.select([channel], [], [], 1)
            if channel.recv_ready():
                print(channel.recv(65536).decode("utf-8", errors="replace"), end="", flush=True)
            if channel.recv_stderr_ready():
                print(channel.recv_stderr(65536).decode("utf-8", errors="replace"), end="", flush=True)
        raise SystemExit(channel.recv_exit_status())
except (paramiko.SSHException, OSError) as error:
    print("SSH operation failed: " + type(error).__name__, file=sys.stderr)
    raise SystemExit(1)
finally:
    client.close()
