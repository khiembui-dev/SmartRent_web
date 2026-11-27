"""Write private server config outside Git. Chatbot and Pay2S keys are copied from this machine's .NET User Secrets."""
import json
import os
import pathlib
import secrets

private = pathlib.Path(os.environ["LOCALAPPDATA"]) / "SmartRent/deploy"
folder = private / "server-config"
folder.mkdir(parents=True, exist_ok=True)
state_file = folder / "database-passwords.json"
if state_file.exists():
    passwords = json.loads(state_file.read_text())
else:
    passwords = {"postgres": secrets.token_urlsafe(36), "app": secrets.token_urlsafe(36)}
    state_file.write_text(json.dumps(passwords), encoding="utf-8")
user_secrets = json.loads((pathlib.Path(os.environ["APPDATA"]) / "Microsoft/UserSecrets/smartrent-api/secrets.json").read_text(encoding="utf-8-sig"))
chatbot = {k.split(":", 1)[1]: v for k, v in user_secrets.items() if k.startswith("Chatbot:")}
# Pay2S: khóa và tài khoản nhận tiền lấy từ User Secrets (backend/configure-pay2s-local.ps1); URL và chế độ do production quyết định.
pay2s = {k.split(":", 1)[1]: v for k, v in user_secrets.items() if k.startswith("Pay2S:")}
missing = [k for k in ("PartnerCode", "AccessKey", "SecretKey", "BankId", "AccountNumber") if not pay2s.get(k)]
if missing:
    raise SystemExit("Pay2S user secrets missing: " + ", ".join(missing) + ". Run backend/configure-pay2s-local.ps1 first.")
if str(pay2s.get("Sandbox", "false")).lower() == "true":
    raise SystemExit("Pay2S user secrets are sandbox keys; configure production keys before preparing the server.")
pay2s = {k: v for k, v in pay2s.items() if k in ("PartnerCode", "AccessKey", "SecretKey", "BankId", "AccountNumber", "PartnerName")}
pay2s.update(Enabled=True, Sandbox=False, IpnUrl="https://hhmkk.id.vn/api/v1/pay2s/ipn", ReturnBaseUrl="https://hhmkk.id.vn", IpnListenerPort=0)
config = {
    "ConnectionStrings": {"SmartRent": "Host=db;Port=5432;Database=smartrent;Username=smartrent_app;Password=" + passwords["app"] + ";SearchPath=smartrent,public;Maximum Pool Size=50;Timeout=15;Command Timeout=30"},
    "AllowedHosts": "hhmkk.id.vn;localhost;127.0.0.1",
    "DataProtection": {"KeysPath": "/app/App_Data/keys"},
    "Email": {"FrontendUrl": "https://hhmkk.id.vn", "From": "noreply@hhmkk.id.vn", "UsePickup": False},
    "Chatbot": chatbot,
    "Pay2S": pay2s,
    # Caddy trong mạng Docker riêng; chỉ proxy này được tin X-Forwarded-For/Proto (rate limit, IPN HTTPS).
    "ReverseProxy": {"TrustedProxies": "172.30.77.10,::ffff:172.30.77.10"},
    "Logging": {"LogLevel": {"Default": "Information", "Microsoft.AspNetCore": "Warning",
                             "Microsoft.EntityFrameworkCore.Database.Command": "Warning", "System.Net.Http.HttpClient": "Warning"}}
}
(folder / "appsettings.Production.json").write_text(json.dumps(config, ensure_ascii=False, indent=2), encoding="utf-8")
(folder / "db.env").write_text("POSTGRES_DB=smartrent\nPOSTGRES_USER=postgres\nPOSTGRES_PASSWORD=" + passwords["postgres"] + "\n", encoding="utf-8")
# ApiPay đã bỏ (Pay2S thay thế): không còn tạo apipay.env; xóa bản cũ nếu còn trong thư mục cấu hình riêng.
(folder / "apipay.env").unlink(missing_ok=True)
manifest = json.loads((private / "release.json").read_text())
(folder / "stack.env").write_text("DOMAIN=hhmkk.id.vn\nRELEASE_TAG=" + manifest["release"] + "\n", encoding="utf-8")
(folder / "role.sql").write_text("""
DO $$ BEGIN
 IF NOT EXISTS(SELECT 1 FROM pg_roles WHERE rolname='smartrent_app') THEN CREATE ROLE smartrent_app LOGIN; END IF;
END $$;
ALTER ROLE smartrent_app WITH LOGIN PASSWORD '""" + passwords["app"] + """';
SELECT smartrent.configure_runtime('smartrent_app');
ALTER ROLE smartrent_app IN DATABASE smartrent SET search_path=smartrent,public;
""", encoding="utf-8")
print("Private production config created outside Git; database credentials are separate from local.")
