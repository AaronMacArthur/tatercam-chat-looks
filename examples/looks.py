"""TaterCam Local API v1. Run with no arguments to list saved Looks."""

import argparse
import http.client
import json
import os
import sys


def request(key, look_id=None):
    """Return the JSON response. A command is sent only for an explicit ID."""
    applying = look_id is not None
    if applying and (not look_id.strip() or len(look_id.encode("utf-16-le")) > 256):
        raise RuntimeError("Provide a nonempty Look ID of up to 128 characters.")
    headers = {"X-TaterCam-Key": key}
    path = "/api/v1/looks"
    body = None
    if applying:
        path += "/apply"
        headers["Content-Type"] = "application/json"
        body = json.dumps({"lookId": look_id}).encode("utf-8")

    # A direct connection ignores proxy settings and never follows redirects.
    conn = http.client.HTTPConnection("127.0.0.1", 5179, timeout=65 if applying else 5)
    try:
        conn.request("POST" if applying else "GET", path, body=body, headers=headers)
        response = conn.getresponse()
        if response.status != 200:
            hints = {
                401: "Check the pairing code before trying again.",
                409: "TaterCam is busy. Drop this command.",
                429: "Pause requests and check the pairing code.",
                504: "Outcome unknown. Check the active Look before another command.",
            }
            raise RuntimeError(f"HTTP {response.status}. " + hints.get(response.status, "See README.md."))
        result = json.loads(response.read())
        if not isinstance(result, dict) or result.get("ok") is not True:
            raise ValueError("Unexpected reply.")
        return result
    finally:
        conn.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--apply", metavar="LOOK_ID", help="apply one complete saved Look")
    args = parser.parse_args()
    key = os.environ.get("TATERCAM_KEY", "").strip()
    if not key or not all(32 <= ord(c) <= 126 for c in key):
        parser.error("Set TATERCAM_KEY to the pairing code from TaterCam Settings.")
    try:
        print(json.dumps(request(key, args.apply), indent=2))
    except RuntimeError as error:
        sys.exit(str(error))
    except (OSError, http.client.HTTPException, ValueError):
        # Avoid printing request headers or exception details containing secrets.
        sys.exit("No valid reply from TaterCam. Check the app and active Look. Do not auto-retry.")


if __name__ == "__main__":
    main()
