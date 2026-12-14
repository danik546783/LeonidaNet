"""Minimal SSH helper for LeonidaNet VPS automation.

Reads connection params from environment variables so secrets never live in
the repo:
    VPS_HOST   (default 82.24.145.109)
    VPS_USER   (default root)
    VPS_PORT   (default 22)
    VPS_PASS   (required; password auth)

Usage as a module:
    from tools.vps_client import run, put_file
"""
from __future__ import annotations

import os
import posixpath
import stat

try:
    import paramiko
except ImportError:  # pragma: no cover
    paramiko = None


def _client() -> "paramiko.SSHClient":
    if paramiko is None:
        raise RuntimeError("paramiko is not installed; run pip install --target .deploy_deps paramiko")
    host = os.environ.get("VPS_HOST", "82.24.145.109")
    user = os.environ.get("VPS_USER", "root")
    port = int(os.environ.get("VPS_PORT", "22"))
    password = os.environ.get("VPS_PASS", "")
    if not password:
        raise RuntimeError("VPS_PASS environment variable is not set")
    cli = paramiko.SSHClient()
    cli.set_missing_host_key_policy(paramiko.AutoAddPolicy())
    cli.connect(hostname=host, port=port, username=user, password=password,
                timeout=20, banner_timeout=20, auth_timeout=20,
                look_for_keys=False, allow_agent=False)
    return cli


def run(cmd: str, timeout: int = 120) -> tuple[int, str, str]:
    """Run a remote command; return (exit_code, stdout, stderr)."""
    cli = _client()
    try:
        _, out, err = cli.exec_command(cmd, timeout=timeout)
        o = out.read().decode("utf-8", "replace")
        e = err.read().decode("utf-8", "replace")
        rc = out.channel.recv_exit_status()
        return rc, o, e
    finally:
        cli.close()


def put_file(local_path: str, remote_path: str) -> None:
    cli = _client()
    try:
        sftp = cli.open_sftp()
        try:
            remote_dir = posixpath.dirname(remote_path)
            if remote_dir:
                _mkdirs(sftp, remote_dir)
            sftp.put(local_path, remote_path)
        finally:
            sftp.close()
    finally:
        cli.close()


def get_file(remote_path: str, local_path: str) -> None:
    cli = _client()
    try:
        sftp = cli.open_sftp()
        try:
            sftp.get(remote_path, local_path)
        finally:
            sftp.close()
    finally:
        cli.close()


def _mkdirs(sftp: "paramiko.SFTPClient", remote_dir: str) -> None:
    parts = [p for p in remote_dir.split("/") if p]
    cur = "/" if remote_dir.startswith("/") else ""
    for part in parts:
        cur = posixpath.join(cur, part)
        try:
            sftp.stat(cur)
        except IOError:
            sftp.mkdir(cur)