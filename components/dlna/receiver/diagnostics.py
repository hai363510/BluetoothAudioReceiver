"""Bounded, persistent receiver and VLC diagnostics with URL redaction."""
import logging
from logging.handlers import RotatingFileHandler
from pathlib import Path
import re
import time


def redact_log(text):
    # VLC also prints bare request paths and decoded playlist item names.
    text = re.sub(r"\b(?:https?|rtsp)://[^\s<>\"']+", _safe_url, text)
    text = re.sub(r"[^\s<>\"']*\?[^\s<>\"']+", "[media-query-redacted]", text)
    text = re.sub(r"(?:&(?:amp;)?[A-Za-z_][A-Za-z0-9_]*=[^\s<>\"']*)+",
                  "[query-fragment-redacted]", text)
    text = re.sub(r"(?i)(authorization:|--http-password=).*", r"\1[redacted]", text)
    return text


def _safe_url(match):
    value = match.group(0).split("?", 1)[0].split("#", 1)[0]
    return re.sub(r"(://)[^/]*@", r"\1", value)


class DiagnosticFormatter(logging.Formatter):
    converter = time.localtime

    def format(self, record):
        return redact_log(super().format(record))


def configure_dlna_logging(log_dir, level="INFO"):
    directory = Path(log_dir).resolve()
    directory.mkdir(parents=True, exist_ok=True)
    formatter = DiagnosticFormatter("%(asctime)s %(levelname)s %(name)s: %(message)s",
                                    datefmt="%Y-%m-%dT%H:%M:%S%z")
    root = logging.getLogger()
    root.setLevel(level)
    console = logging.StreamHandler()
    console.setFormatter(formatter)
    receiver = RotatingFileHandler(str(directory / "receiver.log"), maxBytes=5*1024*1024,
                                   backupCount=5, encoding="utf-8")
    receiver.setFormatter(formatter)
    root.addHandler(console)
    root.addHandler(receiver)
    vlc = logging.getLogger("receiver.vlc")
    vlc.setLevel(logging.DEBUG)
    vlc.propagate = False
    handler = RotatingFileHandler(str(directory / "vlc.log"), maxBytes=10*1024*1024,
                                  backupCount=5, encoding="utf-8")
    handler.setFormatter(formatter)
    vlc.addHandler(handler)
    root.info("DLNA diagnostics enabled: directory=%s timezone=local", directory)
