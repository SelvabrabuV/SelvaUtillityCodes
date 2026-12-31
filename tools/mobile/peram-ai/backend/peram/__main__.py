"""python -m peram serve [--lan] | pair [--name X] [--url https://...] | devices | revoke <id>"""
from __future__ import annotations

import argparse
import json
import logging

import segno
import uvicorn

from .app import create_app, quiet_http_logs
from .config import load
from .db import Database
from .tls import ensure_certificate, lan_ip


def main() -> None:
    parser = argparse.ArgumentParser(prog="python -m peram")
    sub = parser.add_subparsers(dest="command", required=True)
    serve = sub.add_parser("serve", help="start the gateway over HTTPS")
    serve.add_argument("--lan", action="store_true", help="also accept phones on this network (default: this computer only)")
    pair = sub.add_parser("pair", help="show a pairing code for one phone")
    pair.add_argument("--name", default="phone")
    pair.add_argument("--url", help="public address with its own trusted certificate, such as a Tailscale name")
    pair.add_argument("--emulator", action="store_true", help="use the Android emulator's address for this computer")
    sub.add_parser("devices", help="list paired phones")
    revoke = sub.add_parser("revoke", help="cut off a phone")
    revoke.add_argument("id", type=int)
    args = parser.parse_args()

    settings = load()
    if args.command == "serve":
        logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s")
        quiet_http_logs()
        cert, key, _ = ensure_certificate(settings.data_dir)
        host = "0.0.0.0" if args.lan else "127.0.0.1"
        print(f"Peram gateway on https://{lan_ip() if args.lan else '127.0.0.1'}:{settings.port}  search={settings.search_provider}  photos={settings.vision_provider}")
        uvicorn.run(create_app(settings), host=host, port=settings.port, ssl_certfile=str(cert), ssl_keyfile=str(key), access_log=False, log_level="warning")
        return

    db = Database(settings.data_dir / "peram.db")
    if args.command == "pair":
        _, _, fingerprint = ensure_certificate(settings.data_dir)
        if args.url and not args.url.startswith("https://"):
            parser.error("--url must start with https://")
        url = args.url or f"https://{'10.0.2.2' if args.emulator else lan_ip()}:{settings.port}"
        code = json.dumps({"peram": 1, "url": url, "token": db.add_device(args.name), "pin": "" if args.url else fingerprint}, separators=(",", ":"))
        segno.make(code, error="l").terminal(compact=True)
        print("\nIn the app: Settings > Connect to computer > Scan. Or paste this line. Treat it like a password.\n")
        print(code)
    elif args.command == "devices":
        for number, name, created, revoked in db.devices():
            print(f"{number}  {name}  added {created[:10]}  {'revoked' if revoked else 'active'}")
    elif args.command == "revoke":
        print("Revoked." if db.revoke(args.id) else "No active phone has that number.")
    db.close()


if __name__ == "__main__":
    main()
