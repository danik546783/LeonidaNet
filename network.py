"""MYRL v1 latency checks and the GitHub Releases updater."""

import json
import queue
import re
import selectors
import socket
import struct
import threading
import time
import urllib.error
import urllib.request
from html.parser import HTMLParser
from urllib.parse import quote, urljoin, urlsplit

from packaging.version import Version, InvalidVersion

from game import DEFAULT_RELAYS
from installer import ASSET


VERSION = "2.0.0"
STATUS_URL = "https://raw.githubusercontent.com/danik546783/LeonidaNet/main/status.json"
MANIFEST_URL = STATUS_URL.replace("status.json", "manifest.json")


def manifest():
    with request(MANIFEST_URL) as response:
        body = response.read(65537)
    if len(body) > 65536:
        raise ValueError("The download manifest exceeds 64 KiB.")
    data = json.loads(body)
    if not isinstance(data, dict):
        raise ValueError("Invalid download manifest.")
    return data


# v3.3.7 has no ping opcode. A registration with reserved peer ID zero returns
# a validation reply before creating any room or peer. Confirmed on the bundled relay.
_BODY = struct.pack("<IBBH", 0, 0, 3, 0) + b"RTT"
PROBE = struct.pack("<4sBBH", b"MYRL", 1, 1, len(_BODY)) + _BODY


def relay_reply(data):
    if len(data) < 10:
        return False
    magic, version, kind, size = struct.unpack_from("<4sBBH", data)
    return (magic, version, kind, size) == (b"MYRL", 1, 9, len(data) - 8) and data[9] == size - 2


def ping(port, addresses, deadline):
    with selectors.DefaultSelector() as selector:
        sockets = []
        try:
            for family, address in addresses:
                try:
                    sock = socket.socket(family, socket.SOCK_DGRAM)
                    sockets.append(sock)
                    sock.setblocking(False)
                    sock.connect((address[0], port, *address[2:]))
                    start = time.perf_counter()
                    sock.send(PROBE)
                    selector.register(sock, selectors.EVENT_READ, start)
                except OSError:
                    continue
            while selector.get_map() and time.perf_counter() < deadline:
                for key, _ in selector.select(max(0, deadline - time.perf_counter())):
                    try:
                        data = key.fileobj.recv(1500)
                        if relay_reply(data):
                            count = re.search(rb"\bplayers\s*[:=]\s*(\d+)\b", data[10:], re.I)
                            return (time.perf_counter() - key.data) * 1000, int(count[1]) if count else 0
                    except OSError:
                        selector.unregister(key.fileobj)
        finally:
            for sock in sockets:
                sock.close()
    return None


def refresh(report, relays=DEFAULT_RELAYS):
    results = queue.Queue()
    deadline = time.perf_counter() + 1.5

    def probe(relay):
        try:
            entries = socket.getaddrinfo(relay.host, relay.port, type=socket.SOCK_DGRAM)
            addresses = list(dict.fromkeys((f, addr) for f, _, _, _, addr in entries))
            latency = ping(relay.port, addresses, deadline) if time.perf_counter() < deadline else None
        except OSError:
            latency = None
        results.put((relay, latency))

    pending = set(relays)
    for relay in pending:
        threading.Thread(target=probe, args=(relay,), daemon=True).start()
    while pending:
        try:
            relay, latency = results.get(timeout=max(0, deadline - time.perf_counter()))
        except queue.Empty:
            break
        pending.remove(relay)
        report(relay, latency)
    for relay in pending:
        report(relay, None)


def request(url, accept="application/vnd.github+json"):
    return urllib.request.urlopen(urllib.request.Request(url, headers={
        "User-Agent": f"LeonidaNet/{VERSION}", "Accept": accept,
    }), timeout=12)


def launch_status():
    req = urllib.request.Request(STATUS_URL, headers={
        "User-Agent": f"LeonidaNet/{VERSION}", "Accept": "application/json",
    })
    with urllib.request.urlopen(req, timeout=3) as response:
        body = response.read(16_385)
    if len(body) > 16_384:
        return "", None
    data = json.loads(body)
    if not isinstance(data, dict):
        return "", None
    banner, live = data.get("banner"), data.get("servers_live")
    return (banner.strip() if isinstance(banner, str) else "",
            live if isinstance(live, bool) else None)


class ReleaseHTML(HTMLParser):
    def __init__(self):
        super().__init__()
        self.page_url = ""
        self.links = []
        self.digest = None

    def handle_starttag(self, tag, attrs):
        attrs = dict(attrs)
        if tag == "meta" and attrs.get("property") == "og:url":
            self.page_url = attrs.get("content", "")
        elif tag == "link" and attrs.get("rel") == "canonical":
            self.page_url = attrs.get("href", "")
        elif tag == "a" and attrs.get("href"):
            self.links.append(attrs["href"])
        elif tag == "clipboard-copy" and attrs.get("aria-label") == f"Copy to clipboard digest for {ASSET}":
            self.digest = attrs.get("value")


def read_html(stream):
    body = stream.read(2_000_001)
    if len(body) > 2_000_000:
        raise ValueError("GitHub release page is too large.")
    page = ReleaseHTML()
    page.feed(body.decode("utf-8"))
    page.close()
    return page


def latest_html(base):
    prefix = base + "/tag/"
    with request(base + "/latest", "text/html") as stream:
        url = stream.geturl()
        if not url.startswith(prefix):
            page = read_html(stream)
            urls = (urljoin(base, link) for link in [page.page_url, *page.links])
            url = next((candidate for candidate in urls if candidate.startswith(prefix)), "")
    return {"tag_name": url.removeprefix(prefix)}


def html_assets(base, tag):
    with request(f"{base}/expanded_assets/{quote(tag, safe='')}", "text/html") as stream:
        page = read_html(stream)
    assets = []
    for link in page.links:
        url = urljoin(base, link)
        if url.startswith(base + "/download/"):
            name = urlsplit(url).path.rsplit("/", 1)[-1]
            assets.append({"name": name, "browser_download_url": url,
                           "digest": page.digest if name == ASSET else None})
    return assets


def latest(repo):
    if not re.fullmatch(r"[a-zA-Z0-9][\w.-]*/[a-zA-Z0-9][\w.-]*", repo):
        raise ValueError("Set github_repo to owner/repository in launcher_config.json.")
    base = f"https://github.com/{repo}/releases"
    try:
        with request(f"https://api.github.com/repos/{repo}/releases/latest") as stream:
            data = json.loads(stream.read(2_000_000))
        from_html = False
    except urllib.error.HTTPError as error:
        if error.code == 404:
            error.close()
            return None, "No published release"
        if error.code not in (403, 429):
            raise
        error.close()
        data = latest_html(base)
        from_html = True

    tag = data["tag_name"]
    try:
        version = Version(tag.removeprefix("v"))
    except InvalidVersion:
        return None, "Unrecognized release tag"
    if data.get("draft") or data.get("prerelease") or version.is_prerelease or version <= Version(VERSION):
        return None, "Up to date"

    assets = html_assets(base, tag) if from_html else data.get("assets", [])
    result = {"browser_download_url": base + "/latest/download/" + ASSET}
    checksums = []
    names = {item.get("name", "").casefold() for item in assets}
    for item in assets:
        name = item.get("name", "")
        if name != ASSET and not name.lower().endswith(".sha256"):
            continue
        url = item.get("browser_download_url")
        if not url and name == ASSET:
            result.update(item, browser_download_url=result["browser_download_url"])
            continue
        if url != f"{base}/download/{quote(tag, safe='')}/{quote(name, safe='')}":
            raise ValueError("Unexpected GitHub release asset URL.")
        if name == ASSET:
            result.update(item)
        elif name[:-7].casefold() == ASSET.casefold() or name[:-7].casefold() not in names:
            # Skip checksums dedicated to another named release asset.
            checksums.append((name, url))
    if checksums:
        result["checksums"] = checksums
    return result, f"v{version}"
