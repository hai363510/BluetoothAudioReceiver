import enum
import base64
import json
import logging
import os
import re
import secrets
import shutil
import socket
import subprocess
import sys
import ctypes
import threading
import time
from dataclasses import dataclass
from typing import Callable, List, Optional
from urllib.parse import urlencode, urlsplit
from urllib.request import Request, urlopen


class TransportState(str, enum.Enum):
    NO_MEDIA_PRESENT = "NO_MEDIA_PRESENT"
    STOPPED = "STOPPED"
    PLAYING = "PLAYING"
    PAUSED_PLAYBACK = "PAUSED_PLAYBACK"
    TRANSITIONING = "TRANSITIONING"


@dataclass
class PlayerSnapshot:
    state: TransportState = TransportState.NO_MEDIA_PRESENT
    uri: str = ""
    title: str = ""
    metadata: str = ""
    duration_ms: int = 0
    position_ms: int = 0
    volume: int = 100
    muted: bool = False


VLC_VOLUME_SCALE = 2
VLC_VOLUME_MAX = 200


def to_vlc_volume(dlna_volume: int) -> int:
    return min(VLC_VOLUME_MAX, max(0, dlna_volume * VLC_VOLUME_SCALE))


def from_vlc_volume(vlc_volume: int) -> int:
    vlc_volume = min(VLC_VOLUME_MAX, max(0, vlc_volume))
    return (vlc_volume + VLC_VOLUME_SCALE - 1) // VLC_VOLUME_SCALE


class Player:
    """Small backend contract used by the UPnP services."""

    def snapshot(self) -> PlayerSnapshot:
        raise NotImplementedError

    def set_uri(self, uri: str, metadata: str = "", title: str = "") -> None:
        raise NotImplementedError

    def play(self) -> None:
        raise NotImplementedError

    def pause(self) -> None:
        raise NotImplementedError

    def stop(self) -> None:
        raise NotImplementedError

    def seek(self, milliseconds: int) -> None:
        raise NotImplementedError

    def set_volume(self, volume: int) -> None:
        raise NotImplementedError

    def set_mute(self, muted: bool) -> None:
        raise NotImplementedError

    def close(self) -> None:
        pass


_DLL_DIRECTORY_HANDLES = []


def _prepare_windows_vlc() -> None:
    if sys.platform != "win32":
        return
    candidates = [
        os.environ.get("VLC_HOME"),
        os.path.join(os.environ.get("ProgramFiles", ""), "VideoLAN", "VLC"),
        os.path.join(os.environ.get("ProgramFiles(x86)", ""), "VideoLAN", "VLC"),
    ]
    for path in candidates:
        if path and os.path.isfile(os.path.join(path, "libvlc.dll")):
            os.environ["PATH"] = path + os.pathsep + os.environ.get("PATH", "")
            add_directory = getattr(os, "add_dll_directory", None)
            if add_directory:
                _DLL_DIRECTORY_HANDLES.append(add_directory(path))
            return


def load_vlc():
    _prepare_windows_vlc()
    try:
        import vlc
    except (ImportError, OSError) as exc:
        raise RuntimeError("python-vlc/libVLC is unavailable; install VLC and python-vlc") from exc
    try:
        instance = vlc.Instance("--intf=dummy")
        if instance is None:
            raise RuntimeError("libVLC returned no instance")
        instance.release()
    except Exception as exc:
        raise RuntimeError("libVLC could not be loaded; install VLC or configure its library path") from exc
    return vlc


def find_vlc_executable(configured_path: Optional[str] = None) -> str:
    """Locate the standalone VLC program, accepting either a file or directory."""
    candidates = [configured_path, os.environ.get("VLC_HOME")]
    if sys.platform == "win32":
        candidates.extend((
            os.path.join(os.environ.get("ProgramFiles", ""), "VideoLAN", "VLC"),
            os.path.join(os.environ.get("ProgramFiles(x86)", ""), "VideoLAN", "VLC"),
        ))
    for candidate in candidates:
        if not candidate:
            continue
        path = os.path.abspath(os.path.expanduser(candidate))
        if os.path.isdir(path):
            path = os.path.join(path, "vlc.exe" if sys.platform == "win32" else "vlc")
        if os.path.isfile(path):
            return path
    discovered = shutil.which("vlc")
    if discovered:
        return discovered
    raise RuntimeError("VLC executable was not found; install VLC or use --vlc-path")


def _windows_screen_origin(screen: int):
    """Return the top-left corner of DISPLAY(screen + 1), if it exists."""
    if sys.platform != "win32":
        return None

    class Rect(ctypes.Structure):
        _fields_ = [("left", ctypes.c_long), ("top", ctypes.c_long),
                    ("right", ctypes.c_long), ("bottom", ctypes.c_long)]

    class MonitorInfo(ctypes.Structure):
        _fields_ = [("cbSize", ctypes.c_ulong), ("rcMonitor", Rect),
                    ("rcWork", Rect), ("dwFlags", ctypes.c_ulong),
                    ("szDevice", ctypes.c_wchar * 32)]

    monitors = []
    callback_type = ctypes.WINFUNCTYPE(
        ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p,
        ctypes.POINTER(Rect), ctypes.c_ssize_t)

    @callback_type
    def collect(monitor, _device_context, _rect, _data):
        info = MonitorInfo()
        info.cbSize = ctypes.sizeof(info)
        if ctypes.windll.user32.GetMonitorInfoW(monitor, ctypes.byref(info)):
            match = re.search(r"DISPLAY(\d+)$", info.szDevice, re.IGNORECASE)
            number = int(match.group(1)) if match else 10000 + len(monitors)
            monitors.append((number, info.rcMonitor.left, info.rcMonitor.top))
        return True

    ctypes.windll.user32.EnumDisplayMonitors(None, None, collect, 0)
    monitors.sort(key=lambda item: item[0])
    if screen >= len(monitors):
        raise ValueError(
            "screen %d does not exist; Windows reports %d active display(s)"
            % (screen, len(monitors)))
    return monitors[screen][1], monitors[screen][2]


class VlcPlayer(Player):
    def __init__(self, fullscreen: bool = True, screen: int = 0,
                 vlc_args: Optional[List[str]] = None):
        self._vlc = load_vlc()
        args = ["--intf=dummy", "--no-video-title-show"]
        origin = _windows_screen_origin(screen)
        if origin is not None:
            args.extend(("--video-x=%d" % origin[0], "--video-y=%d" % origin[1]))
        args.append("--fullscreen" if fullscreen else "--no-fullscreen")
        args.extend(vlc_args or [])
        self._instance = self._vlc.Instance(*args)
        self._player = self._instance.media_player_new()
        self._snapshot = PlayerSnapshot()
        self._listeners: List[Callable[[], None]] = []
        self._loop = None
        self._log = logging.getLogger(__name__)
        manager = self._player.event_manager()
        for event_name in (
            "MediaPlayerOpening", "MediaPlayerPlaying", "MediaPlayerPaused",
            "MediaPlayerStopped", "MediaPlayerEndReached", "MediaPlayerEncounteredError",
            "MediaPlayerTimeChanged", "MediaPlayerLengthChanged",
        ):
            event_type = getattr(self._vlc.EventType, event_name)
            manager.event_attach(event_type, self._on_vlc_event)

    def add_listener(self, listener: Callable[[], None]) -> None:
        self._listeners.append(listener)

    def _notify(self) -> None:
        for listener in self._listeners:
            try:
                listener()
            except Exception:
                self._log.exception("player listener failed")

    def _on_vlc_event(self, event) -> None:
        name = str(event.type)
        mapping = {
            "MediaPlayerOpening": TransportState.TRANSITIONING,
            "MediaPlayerPlaying": TransportState.PLAYING,
            "MediaPlayerPaused": TransportState.PAUSED_PLAYBACK,
            "MediaPlayerStopped": TransportState.STOPPED,
            "MediaPlayerEndReached": TransportState.STOPPED,
            "MediaPlayerEncounteredError": TransportState.STOPPED,
        }
        for suffix, state in mapping.items():
            if name.endswith(suffix):
                self._snapshot.state = state
                log_method = self._log.error if state == TransportState.STOPPED and suffix == "MediaPlayerEncounteredError" else self._log.debug
                log_method("VLC event %s; state=%s", suffix, state.value)
                break
        self._snapshot.position_ms = max(0, self._player.get_time())
        self._snapshot.duration_ms = max(0, self._player.get_length())
        self._notify()

    def snapshot(self) -> PlayerSnapshot:
        self._snapshot.position_ms = max(0, self._player.get_time())
        self._snapshot.duration_ms = max(0, self._player.get_length())
        current_volume = self._player.audio_get_volume()
        if current_volume >= 0:
            self._snapshot.volume = from_vlc_volume(current_volume)
        current_mute = self._player.audio_get_mute()
        if current_mute >= 0:
            self._snapshot.muted = bool(current_mute)
        return PlayerSnapshot(**vars(self._snapshot))

    def set_uri(self, uri: str, metadata: str = "", title: str = "") -> None:
        parsed = urlsplit(uri)
        host = parsed.hostname or "unknown"
        port = parsed.port
        self._log.info("VLC opening media from %s://%s%s", parsed.scheme or "unknown",
                       host, (":" + str(port)) if port else "")
        media = self._instance.media_new(uri)
        self._player.set_media(media)
        self._snapshot = PlayerSnapshot(uri=uri, metadata=metadata, title=title,
                                        volume=self._snapshot.volume, muted=self._snapshot.muted,
                                        state=TransportState.STOPPED)
        self._notify()

    def play(self) -> None:
        result = self._player.play()
        self._log.debug("VLC play request result=%d", result)
        if result == -1:
            raise RuntimeError("VLC rejected the media")
        self._snapshot.state = TransportState.TRANSITIONING
        self._notify()

    def pause(self) -> None:
        self._player.set_pause(1)
        self._snapshot.state = TransportState.PAUSED_PLAYBACK
        self._notify()

    def stop(self) -> None:
        self._player.stop()
        self._snapshot.state = TransportState.STOPPED
        self._notify()

    def seek(self, milliseconds: int) -> None:
        if self._player.set_time(milliseconds) == -1:
            raise RuntimeError("media is not seekable")
        self._notify()

    def set_volume(self, volume: int) -> None:
        vlc_volume = to_vlc_volume(volume)
        if self._player.audio_set_volume(vlc_volume) == -1:
            raise ValueError("VLC rejected the volume")
        self._snapshot.volume = volume
        self._log.debug("volume scale: DLNA %d%% -> VLC %d%%", volume, vlc_volume)
        self._notify()

    def set_mute(self, muted: bool) -> None:
        self._player.audio_set_mute(muted)
        self._snapshot.muted = muted
        self._notify()

    def close(self) -> None:
        self._player.stop()
        self._player.release()
        self._instance.release()


class VlcProcessPlayer(Player):
    """VLC backend that uses a normal, independently closable VLC process."""

    HTTP_VOLUME_MAX = 512

    def __init__(self, fullscreen: bool = True, screen: int = 0,
                 vlc_args: Optional[List[str]] = None,
                 vlc_path: Optional[str] = None,
                 monitor_interval: float = 0.5):
        self._executable = find_vlc_executable(vlc_path)
        self._fullscreen = fullscreen
        self._screen = screen
        self._vlc_args = list(vlc_args or [])
        self._snapshot = PlayerSnapshot()
        self._listeners: List[Callable[[], None]] = []
        self._process = None
        self._http_port = 0
        self._http_password = ""
        self._generation = 0
        self._closed = False
        self._lock = threading.RLock()
        self._monitor_interval = monitor_interval
        self._monitor_stop = threading.Event()
        self._monitor_thread = None
        self._log = logging.getLogger(__name__)
        self._vlc_log = logging.getLogger("receiver.vlc")
        self._last_diagnostic = 0.0
        self._last_control_warning = 0.0
        self._started_at = 0.0
        self._last_stats = {}
        if monitor_interval > 0:
            self._monitor_thread = threading.Thread(
                target=self._monitor_loop, name="vlc-process-monitor", daemon=True)
            self._monitor_thread.start()

    def add_listener(self, listener: Callable[[], None]) -> None:
        self._listeners.append(listener)

    def _notify(self) -> None:
        for listener in self._listeners:
            try:
                listener()
            except Exception:
                self._log.exception("player listener failed")

    @staticmethod
    def _free_loopback_port() -> int:
        with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as listener:
            listener.bind(("127.0.0.1", 0))
            return listener.getsockname()[1]

    def _command(self, port: int, password: str) -> List[str]:
        args = [
            self._executable,
            "--no-one-instance",
            "--intf=qt",
            "--extraintf=http",
            "--http-host=127.0.0.1",
            "--http-port=%d" % port,
            "--http-password=%s" % password,
            "--embedded-video",
            "--no-qt-system-tray",
            "--no-qt-start-minimized",
            "--no-qt-updates-notif",
            "--no-qt-privacy-ask",
            "--play-and-exit",
            "--no-video-title-show",
            "--verbose=2",
            "--fullscreen" if self._fullscreen else "--no-fullscreen",
        ]
        origin = _windows_screen_origin(self._screen)
        if origin is not None:
            args.extend(("--video-x=%d" % origin[0], "--video-y=%d" % origin[1]))
        args.extend(self._vlc_args)
        args.append(self._snapshot.uri)
        return args

    def _read_vlc_output(self, process, generation):
        stream = process.stderr
        try:
            while True:
                line = stream.readline(65536)
                if not line:
                    break
                self._vlc_log.debug("session=%d pid=%s %s", generation,
                                    process.pid, line.decode("utf-8", errors="replace").rstrip())
        except (OSError, ValueError):
            self._log.exception("VLC diagnostic pipe failed; session=%d", generation)
        finally:
            stream.close()

    def _log_windows_video_windows(self, pid):
        if sys.platform != "win32":
            return
        from ctypes import wintypes
        user32 = ctypes.windll.user32
        user32.GetProcessWindowStation.restype = wintypes.HANDLE
        user32.GetThreadDesktop.restype = wintypes.HANDLE
        user32.GetUserObjectInformationW.argtypes = [wintypes.HANDLE, ctypes.c_int,
            wintypes.LPVOID, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD)]
        def object_name(handle):
            buffer = ctypes.create_unicode_buffer(256)
            needed = wintypes.DWORD()
            if user32.GetUserObjectInformationW(handle, 2, buffer, ctypes.sizeof(buffer), ctypes.byref(needed)):
                return buffer.value
            return "unavailable"
        windows = []
        callback_type = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
        user32.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
        user32.GetWindowRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
        user32.IsWindowVisible.argtypes = [wintypes.HWND]
        user32.IsIconic.argtypes = [wintypes.HWND]
        @callback_type
        def collect(hwnd, _data):
            owner = wintypes.DWORD()
            user32.GetWindowThreadProcessId(hwnd, ctypes.byref(owner))
            if owner.value == pid:
                rect = wintypes.RECT()
                user32.GetWindowRect(hwnd, ctypes.byref(rect))
                windows.append({"visible": bool(user32.IsWindowVisible(hwnd)),
                                "minimized": bool(user32.IsIconic(hwnd)),
                                "rect": [rect.left, rect.top, rect.right, rect.bottom]})
            return True
        user32.EnumWindows(collect, 0)
        self._log.info("VLC Windows display pid=%s station=%s desktop=%s windows=%s", pid,
                       object_name(user32.GetProcessWindowStation()),
                       object_name(user32.GetThreadDesktop(ctypes.windll.kernel32.GetCurrentThreadId())), windows)

    @staticmethod
    def _authorization(password: str) -> str:
        token = base64.b64encode((":" + password).encode("utf-8")).decode("ascii")
        return "Basic " + token

    def _request(self, port: int, password: str, command: Optional[str] = None,
                 **parameters):
        query = dict(parameters)
        if command:
            query["command"] = command
        url = "http://127.0.0.1:%d/requests/status.json" % port
        if query:
            url += "?" + urlencode(query)
        request = Request(url, headers={"Authorization": self._authorization(password)})
        with urlopen(request, timeout=1.0) as response:
            return json.loads(response.read().decode("utf-8"))

    def _wait_for_http(self, process, port: int, password: str):
        deadline = time.monotonic() + 5.0
        last_error = None
        while time.monotonic() < deadline:
            if process.poll() is not None:
                raise RuntimeError("VLC exited during startup with code %s" % process.returncode)
            try:
                return self._request(port, password)
            except (OSError, ValueError, json.JSONDecodeError) as exc:
                last_error = exc
                time.sleep(0.1)
        raise RuntimeError("VLC local control interface did not start: %s" % last_error)

    def _http_volume(self, volume: int) -> int:
        return round(volume * self.HTTP_VOLUME_MAX / 100)

    def _apply_status(self, status, generation: int, notify_state: bool = True) -> None:
        mapping = {
            "playing": TransportState.PLAYING,
            "paused": TransportState.PAUSED_PLAYBACK,
            "stopped": TransportState.STOPPED,
        }
        changed = False
        with self._lock:
            if generation != self._generation:
                return
            state = mapping.get(str(status.get("state", "")).lower())
            if state and state != self._snapshot.state:
                self._log.info("VLC state %s -> %s; session=%d", self._snapshot.state.value,
                               state.value, generation)
                self._snapshot.state = state
                changed = True
            try:
                position = max(0, int(float(status.get("time", 0)) * 1000))
                duration = max(0, int(float(status.get("length", 0)) * 1000))
                # VLC clears its input on EOF; retain the last useful position.
                if state != TransportState.STOPPED or position:
                    self._snapshot.position_ms = position
                if state != TransportState.STOPPED or duration:
                    self._snapshot.duration_ms = duration
            except (TypeError, ValueError):
                pass
            now = time.monotonic()
            stats = status.get("stats") or {}
            if stats:
                self._last_stats = {key: stats.get(key) for key in (
                    "readbytes", "inputbitrate", "decodedvideo", "displayedpictures",
                    "lostpictures", "decodedaudio", "playedabuffers", "lostabuffers",
                    "demuxcorrupted", "demuxdiscontinuity")}
            if now - self._last_diagnostic >= 10:
                categories = (status.get("information") or {}).get("category") or {}
                streams = {name: {key: value for key, value in details.items()
                                 if key in ("Type", "Codec", "Resolution", "Video_resolution", "Frame_rate")}
                           for name, details in categories.items()
                           if name.lower().startswith("stream") and isinstance(details, dict)}
                self._log.info("VLC progress session=%d state=%s position_ms=%d duration_ms=%d stats=%s streams=%s",
                               generation, self._snapshot.state.value, self._snapshot.position_ms,
                               self._snapshot.duration_ms, self._last_stats, streams)
                self._last_diagnostic = now
                if self._process is not None:
                    self._log_windows_video_windows(self._process.pid)
        if changed and notify_state:
            self._notify()

    def _active_session(self):
        with self._lock:
            process = self._process
            if process is None:
                return None
            return process, self._http_port, self._http_password, self._generation

    def _mark_process_stopped(self, process, generation: int) -> None:
        changed = False
        with self._lock:
            if process is not self._process or generation != self._generation:
                return
            self._process = None
            self._generation += 1
            if self._snapshot.state != TransportState.STOPPED:
                self._snapshot.state = TransportState.STOPPED
                changed = True
        self._log.info("VLC exited; session=%d exit_code=%s elapsed_s=%.1f last_position_ms=%d duration_ms=%d stats=%s; reason requires VLC/control logs",
                       generation, process.returncode, time.monotonic() - self._started_at,
                       self._snapshot.position_ms, self._snapshot.duration_ms, self._last_stats)
        if changed:
            self._notify()

    def _monitor_loop(self) -> None:
        while not self._monitor_stop.wait(self._monitor_interval):
            session = self._active_session()
            if session is None:
                continue
            process, port, password, generation = session
            if process.poll() is not None:
                self._mark_process_stopped(process, generation)
                continue
            try:
                status = self._request(port, password)
            except (OSError, ValueError, json.JSONDecodeError) as exc:
                now = time.monotonic()
                if now - self._last_control_warning >= 10:
                    self._log.warning("VLC control unavailable; session=%d error=%s", generation, exc)
                    self._last_control_warning = now
                if process.poll() is not None:
                    self._mark_process_stopped(process, generation)
                continue
            self._apply_status(status, generation)

    def snapshot(self) -> PlayerSnapshot:
        session = self._active_session()
        if session is not None:
            process, port, password, generation = session
            if process.poll() is not None:
                self._mark_process_stopped(process, generation)
            else:
                try:
                    self._apply_status(self._request(port, password), generation,
                                       notify_state=False)
                except (OSError, ValueError, json.JSONDecodeError):
                    pass
        with self._lock:
            return PlayerSnapshot(**vars(self._snapshot))

    def set_uri(self, uri: str, metadata: str = "", title: str = "") -> None:
        self._stop_process("replace media")
        parsed = urlsplit(uri)
        self._log.info("VLC media loaded title=%s source=%s://%s port=%s", title,
                       parsed.scheme or "unknown", parsed.hostname or "unknown", parsed.port)
        with self._lock:
            volume = self._snapshot.volume
            muted = self._snapshot.muted
            self._snapshot = PlayerSnapshot(
                uri=uri, metadata=metadata, title=title, volume=volume, muted=muted,
                state=TransportState.STOPPED)
        self._notify()

    def play(self) -> None:
        self._log.info("player Play requested; state=%s", self._snapshot.state.value)
        if not self._snapshot.uri:
            raise RuntimeError("no media is loaded")
        session = self._active_session()
        if session is not None:
            process, port, password, generation = session
            if process.poll() is None:
                if self._snapshot.state == TransportState.PAUSED_PLAYBACK:
                    status = self._request(port, password, "pl_forceresume")
                    self._apply_status(status, generation)
                    return
                if self._snapshot.state in (TransportState.PLAYING,
                                             TransportState.TRANSITIONING):
                    return
            self._stop_process("restart playback")
        with self._lock:
            if self._closed:
                raise RuntimeError("player is closed")
            port = self._free_loopback_port()
            password = secrets.token_urlsafe(24)
            command = self._command(port, password)
            self._generation += 1
            generation = self._generation
            self._snapshot.state = TransportState.TRANSITIONING
            self._started_at = time.monotonic()
            self._last_diagnostic = 0.0
            self._last_control_warning = 0.0
            self._last_stats = {}
        self._log.info("starting standalone VLC: %s session=%d fullscreen=%s screen=%d options=%s",
                       self._executable, generation, self._fullscreen, self._screen, self._vlc_args)
        try:
            process = subprocess.Popen(command, cwd=os.path.dirname(self._executable),
                                       stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
            with self._lock:
                self._process = process
                self._http_port = port
                self._http_password = password
            threading.Thread(target=self._read_vlc_output, args=(process, generation),
                             name="vlc-diagnostics-%d" % generation, daemon=True).start()
            status = self._wait_for_http(process, port, password)
            desired_volume = 0 if self._snapshot.muted else self._http_volume(self._snapshot.volume)
            status = self._request(port, password, "volume", val=desired_volume)
            self._apply_status(status, generation)
        except Exception:
            self._log.exception("VLC playback startup failed; session=%d", generation)
            self._stop_process("startup failure")
            raise
        self._notify()

    def pause(self) -> None:
        self._log.info("player Pause requested")
        session = self._active_session()
        if session is None:
            raise RuntimeError("VLC is not running")
        process, port, password, generation = session
        if process.poll() is not None:
            self._mark_process_stopped(process, generation)
            raise RuntimeError("VLC window is closed")
        status = self._request(port, password, "pl_forcepause")
        self._apply_status(status, generation)

    def _stop_process(self, reason="Stop requested") -> None:
        with self._lock:
            process = self._process
            self._process = None
            self._generation += 1
            self._snapshot.state = TransportState.STOPPED
        if process is None:
            return
        self._log.info("VLC stopping reason=%s position_ms=%d duration_ms=%d", reason,
                       self._snapshot.position_ms, self._snapshot.duration_ms)
        if process.poll() is None:
            process.terminate()
            try:
                process.wait(timeout=3)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait(timeout=2)
        self._log.info("VLC stop completed reason=%s exit_code=%s elapsed_s=%.1f", reason,
                       process.returncode, time.monotonic() - self._started_at)
        self._notify()

    def stop(self) -> None:
        self._stop_process()

    def seek(self, milliseconds: int) -> None:
        self._log.info("player Seek requested target_ms=%d", milliseconds)
        session = self._active_session()
        if session is None:
            raise RuntimeError("VLC is not running")
        process, port, password, generation = session
        status = self._request(port, password, "seek", val=max(0, milliseconds // 1000))
        self._apply_status(status, generation)

    def set_volume(self, volume: int) -> None:
        with self._lock:
            self._snapshot.volume = volume
            muted = self._snapshot.muted
        session = self._active_session()
        if session is not None and session[0].poll() is None and not muted:
            status = self._request(session[1], session[2], "volume",
                                   val=self._http_volume(volume))
            self._apply_status(status, session[3], notify_state=False)
        self._notify()

    def set_mute(self, muted: bool) -> None:
        with self._lock:
            self._snapshot.muted = muted
            volume = self._snapshot.volume
        session = self._active_session()
        if session is not None and session[0].poll() is None:
            status = self._request(session[1], session[2], "volume",
                                   val=0 if muted else self._http_volume(volume))
            self._apply_status(status, session[3], notify_state=False)
        self._notify()

    def close(self) -> None:
        with self._lock:
            self._closed = True
        self._monitor_stop.set()
        self._stop_process("receiver shutdown")
        if self._monitor_thread and self._monitor_thread is not threading.current_thread():
            self._monitor_thread.join(timeout=2)
