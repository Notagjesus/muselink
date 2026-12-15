#!/usr/bin/env python3
"""Local test client for MuseLink (Project Janus).

The bearer token is read from MUSELINK_TOKEN (legacy JANUS_TOKEN also accepted) or a hidden prompt.
It is never read from a file in this package.
"""

import argparse
import getpass
import json
import os
import sys
import urllib.error
import urllib.request


def request(base_url, token, method, path, payload=None):
    data = None
    headers = {"Accept": "application/json"}
    if token:
        headers["Authorization"] = f"Bearer {token}"
    if payload is not None:
        data = json.dumps(payload).encode("utf-8")
        headers["Content-Type"] = "application/json"

    req = urllib.request.Request(
        base_url.rstrip("/") + path, data=data, headers=headers, method=method
    )
    try:
        with urllib.request.urlopen(req, timeout=15) as response:
            return response.status, response.headers.get_content_type(), response.read()
    except urllib.error.HTTPError as error:
        return error.code, error.headers.get_content_type(), error.read()


def main():
    parser = argparse.ArgumentParser(description="Test the MuseLink local API")
    parser.add_argument(
        "--base-url",
        default=os.environ.get("MUSELINK_URL") or os.environ.get("JANUS_URL", "http://127.0.0.1:8765"),
        help="Base URL (default: http://127.0.0.1:8765)",
    )
    sub = parser.add_subparsers(dest="command", required=True)
    sub.add_parser("health")
    sub.add_parser("status")

    screen = sub.add_parser("screen")
    screen.add_argument("--out", default="screen.png")

    move = sub.add_parser("move")
    move.add_argument("x", type=int)
    move.add_argument("y", type=int)

    click = sub.add_parser("click")
    click.add_argument("--x", type=int)
    click.add_argument("--y", type=int)
    click.add_argument("--button", choices=["left", "right", "middle"], default="left")
    click.add_argument("--double", action="store_true")

    scroll = sub.add_parser("scroll")
    scroll.add_argument("delta", type=int)

    text = sub.add_parser("text")
    text.add_argument("text")

    key = sub.add_parser("key")
    key.add_argument("key")
    key.add_argument("--modifiers", default="", help="Comma-separated, e.g. Ctrl,Shift")

    args = parser.parse_args()
    token = os.environ.get("MUSELINK_TOKEN") or os.environ.get("JANUS_TOKEN", "")
    if args.command != "health" and not token:
        token = getpass.getpass("MuseLink token: ")

    if args.command == "health":
        status, _, body = request(args.base_url, "", "GET", "/health")
    elif args.command == "status":
        status, _, body = request(args.base_url, token, "GET", "/status")
    elif args.command == "screen":
        status, content_type, body = request(args.base_url, token, "GET", "/screen.png")
        if status == 200 and content_type == "image/png":
            with open(args.out, "wb") as output:
                output.write(body)
            print(f"Saved {args.out} ({len(body)} bytes)")
            return 0
    elif args.command == "move":
        status, _, body = request(
            args.base_url, token, "POST", "/mouse/move", {"x": args.x, "y": args.y}
        )
    elif args.command == "click":
        payload = {"button": args.button, "double": args.double}
        if args.x is not None:
            payload["x"] = args.x
        if args.y is not None:
            payload["y"] = args.y
        status, _, body = request(args.base_url, token, "POST", "/mouse/click", payload)
    elif args.command == "scroll":
        status, _, body = request(
            args.base_url, token, "POST", "/mouse/scroll", {"delta": args.delta}
        )
    elif args.command == "text":
        status, _, body = request(
            args.base_url, token, "POST", "/keyboard/text", {"text": args.text}
        )
    elif args.command == "key":
        modifiers = [item.strip() for item in args.modifiers.split(",") if item.strip()]
        status, _, body = request(
            args.base_url,
            token,
            "POST",
            "/keyboard/key",
            {"key": args.key, "modifiers": modifiers},
        )
    else:
        parser.error("unknown command")

    print(f"HTTP {status}")
    try:
        print(json.dumps(json.loads(body.decode("utf-8")), indent=2))
    except Exception:
        print(body.decode("utf-8", errors="replace"))
    return 0 if 200 <= status < 300 else 1


if __name__ == "__main__":
    sys.exit(main())
