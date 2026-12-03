"""Synchronize the public Pisces GitHub release and sign the mirror manifest."""
import base64
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile
import time
from urllib.request import HTTPRedirectHandler, Request, build_opener
from urllib.parse import urlsplit


API = "https://api.github.com/repos/ykz-ykz/Pisces/releases/latest"
REPO = "https://github.com/ykz-ykz/Pisces"
LIMIT = 128 * 1024 * 1024
STATE = Path("/var/lib/pisces-mirror")


class GitHubRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        url = urlsplit(newurl)
        if (url.scheme != "https" or url.port not in (None, 443) or url.username is not None
                or not (url.hostname in {"api.github.com", "github.com"}
                        or (url.hostname or "").endswith(".githubusercontent.com"))):
            raise ValueError("Unexpected release redirect")
        return super().redirect_request(req, fp, code, msg, headers, newurl)


opener = build_opener(GitHubRedirect)


def fetch(url, accept):
    return opener.open(Request(url, headers={
        "User-Agent": "Pisces-release-mirror", "Accept": accept,
    }), timeout=20)


def latest():
    with fetch(API, "application/vnd.github.full+json") as response:
        raw = response.read(1024 * 1024 + 1)
    if len(raw) > 1024 * 1024:
        raise ValueError("Release description too large")
    release = json.loads(raw)
    tag = release["tag_name"]
    if (not re.fullmatch(r"v?(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2}", tag)
            or release["draft"] or release["prerelease"]):
        raise ValueError("Invalid stable release")
    [asset] = [a for a in release["assets"] if a["name"] == "Pisces.exe"]
    if (asset["browser_download_url"] != f"{REPO}/releases/download/{tag}/Pisces.exe"
            or not 0 < asset["size"] <= LIMIT
            or not re.fullmatch(r"sha256:[0-9a-f]{64}", asset["digest"])):
        raise ValueError("Invalid release asset")
    fields = ("tag_name", "name", "published_at", "draft", "prerelease", "body", "body_html")
    clean = {k: release.get(k) for k in fields}
    clean["assets"] = [{k: asset[k] for k in ("name", "browser_download_url", "size", "digest")}]
    return clean


def install_asset(asset, path, stage):
    digest = asset["digest"][7:]
    if path.exists() and path.stat().st_size == asset["size"]:
        with path.open("rb") as existing:
            if hashlib.file_digest(existing, "sha256").hexdigest() == digest:
                return
    path.parent.mkdir(parents=True, exist_ok=True)
    temp = None
    try:
        with tempfile.NamedTemporaryFile(dir=stage, delete=False) as out:
            temp = Path(out.name)
            sha = hashlib.sha256()
            count = 0
            with fetch(asset["browser_download_url"], "application/octet-stream") as response:
                while chunk := response.read(128 * 1024):
                    count += len(chunk)
                    if count > asset["size"]:
                        raise ValueError("Oversized download")
                    sha.update(chunk)
                    out.write(chunk)
        if count != asset["size"] or sha.hexdigest() != digest:
            raise ValueError("Downloaded executable failed SHA-256 or size verification")
        temp.chmod(0o644)
        temp.replace(path)
    finally:
        if temp is not None:
            temp.unlink(missing_ok=True)


def sync(state=STATE):
    public = state / "public"
    stage = state / "private"
    release = latest()
    asset = release["assets"][0]
    path = public / "assets" / asset["digest"][7:] / "Pisces.exe"
    install_asset(asset, path, stage)
    payload = json.dumps({"checked_at": int(time.time()), "release": release},
                         ensure_ascii=False, separators=(",", ":")).encode()
    signature = subprocess.run(
        ["openssl", "dgst", "-sha256", "-sign", str(stage / "signing.pem")],
        input=payload, stdout=subprocess.PIPE, check=True).stdout
    envelope = {k: base64.b64encode(v).decode("ascii")
                for k, v in (("payload", payload), ("signature", signature))}
    temp = stage / "latest.new"
    temp.write_text(json.dumps(envelope, separators=(",", ":")), encoding="ascii")
    temp.chmod(0o644)
    temp.replace(public / "latest.json")
    print(f'{release["tag_name"]} {asset["size"]} {asset["digest"]}', flush=True)


if __name__ == "__main__":
    import fcntl
    with (STATE / "private" / "sync.lock").open("w") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        sync()
