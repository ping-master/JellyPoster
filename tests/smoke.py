#!/usr/bin/env python3
"""Checks of the smoke test, called by tests/smoke.sh: sets up the fresh test server and asks the plugin a few questions.

  python3 tests/smoke.py <server address> <expected plugin version> <log folder of the test server>

Prints one line per check and exits with code 1 if any check fails. Sends nothing to ThePosterDB.
"""
import glob
import json
import secrets
import sys
import time
import urllib.error
import urllib.request

BASE, VERSION, LOG_DIR = sys.argv[1].rstrip("/"), sys.argv[2], sys.argv[3]
CLIENT = 'MediaBrowser Client="smoke-test", Device="cli", DeviceId="jellyposter-smoke", Version="1.0"'
failed = []


def call(method, path, body=None, token=None):
    """Returns (status, body bytes); HTTP errors are returned, not raised."""
    headers = {"Content-Type": "application/json"}
    if token is not False:
        headers["Authorization"] = CLIENT + (f', Token="{token}"' if token else "")
    data = None if body is None else json.dumps(body).encode()
    try:
        with urllib.request.urlopen(urllib.request.Request(BASE + path, method=method, headers=headers, data=data), timeout=120) as r:
            return r.status, r.read()
    except urllib.error.HTTPError as e:
        return e.code, e.read()


def check(label, ok, detail=""):
    print(("ok    " if ok else "FAIL  ") + label + (f" – {detail}" if detail and not ok else ""))
    if not ok:
        failed.append(label)


def wait_for(path, seconds):
    end = time.time() + seconds
    while time.time() < end:
        try:
            if call("GET", path)[0] == 200:
                return True
        except OSError:
            pass
        time.sleep(3)
    return False


if not wait_for("/System/Info/Public", 240) or not wait_for("/Startup/Configuration", 120):
    sys.exit("FAIL  the test server did not start")

# first-run wizard, then sign in as the administrator it created
password = secrets.token_urlsafe(18)
call("POST", "/Startup/Configuration", {"UICulture": "en-US", "MetadataCountryCode": "US", "PreferredMetadataLanguage": "en"})
call("GET", "/Startup/User")
call("POST", "/Startup/User", {"Name": "admin", "Password": password})
call("POST", "/Startup/RemoteAccess", {"EnableRemoteAccess": True, "EnableAutomaticPortMapping": False})
call("POST", "/Startup/Complete")
status, body = call("POST", "/Users/AuthenticateByName", {"Username": "admin", "Pw": password})
if status != 200:
    sys.exit(f"FAIL  could not sign in to the test server (HTTP {status})")
token = json.loads(body)["AccessToken"]
print(f"      test server ready at {BASE} (user admin, password {password})")

plugins = [p for p in json.loads(call("GET", "/Plugins", token=token)[1]) if p["Name"] == "JellyPoster"]
check("plugin is loaded", len(plugins) == 1, "JellyPoster is not in the plugin list")
if plugins:
    check("plugin is active", plugins[0]["Status"] == "Active", f"status {plugins[0]['Status']}")
    check(f"plugin version is {VERSION}", plugins[0]["Version"] == VERSION, f"found {plugins[0]['Version']}")
    check("catalog image is found", plugins[0].get("HasImage") is True)

status, body = call("GET", "/web/configurationpage?name=JellyPoster", token=token)
check("plugin page is served", status == 200 and b'id="JellyPosterPage"' in body, f"HTTP {status}")

for lang, expected in (("en", "Sign in"), ("de", "Anmelden")):
    status, body = call("GET", f"/JellyPoster/Strings?lang={lang}", token=token)
    texts = json.loads(body).get("strings", {}) if status == 200 else {}
    check(f"interface texts ({lang})", texts.get("account.signIn") == expected, f"HTTP {status}")

status, body = call("GET", "/JellyPoster/Library", token=token)
check("library overview answers (empty library)", status == 200 and json.loads(body) == [], f"HTTP {status}")

status, body = call("GET", "/JellyPoster/Tpdb/Status", token=token)
check("ThePosterDB status: not signed in", status == 200 and json.loads(body).get("account") is None, f"HTTP {status}")

tasks = json.loads(call("GET", "/ScheduledTasks", token=token)[1])
check("scheduled task is registered", any(t.get("Key") == "JellyPosterNewSeasons" for t in tasks))

# without a Jellyfin login
check("library needs a login", call("GET", "/JellyPoster/Library", token=False)[0] == 401)
check("image route refuses other hosts", call("GET", "/JellyPoster/Tpdb/Img?u=https://example.com/a.jpg", token=False)[0] == 404)
check("signed image link refuses a wrong signature", call("GET", "/JellyPoster/Bild/Original?p=1&x=9999999999&sig=00", token=False)[0] == 403)

errors = [line for f in glob.glob(LOG_DIR + "/log_*.log") for line in open(f, encoding="utf-8", errors="replace")
          if "JellyPoster" in line and ("[ERR]" in line or "[FTL]" in line)]
check("no plugin errors in the server log", not errors, errors[0].strip()[:200] if errors else "")

print(f"\n{'FAILED: ' + ', '.join(failed) if failed else 'all checks passed'}")
sys.exit(1 if failed else 0)
