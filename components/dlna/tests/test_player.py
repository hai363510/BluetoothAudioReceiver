from receiver import VlcProcessPlayer, from_vlc_volume, to_vlc_volume
from receiver import player as player_module
import io


class FakeVlcProcess:
    def __init__(self):
        self.returncode = None
        self.terminated = False
        self.killed = False
        self.pid = 123
        self.stderr = io.BytesIO(b"")

    def poll(self):
        return self.returncode

    def terminate(self):
        self.terminated = True
        self.returncode = 0

    def kill(self):
        self.killed = True
        self.returncode = -9

    def wait(self, timeout=None):
        return self.returncode


def test_dlna_volume_is_doubled_for_vlc():
    assert to_vlc_volume(0) == 0
    assert to_vlc_volume(25) == 50
    assert to_vlc_volume(50) == 100
    assert to_vlc_volume(100) == 200


def test_vlc_volume_is_capped_at_200():
    assert to_vlc_volume(101) == 200
    assert to_vlc_volume(-1) == 0


def test_vlc_volume_is_reported_in_dlna_zero_to_100_scale():
    assert from_vlc_volume(0) == 0
    assert from_vlc_volume(50) == 25
    assert from_vlc_volume(100) == 50
    assert from_vlc_volume(200) == 100
    assert from_vlc_volume(201) == 100


def standalone_player(tmp_path, monkeypatch):
    executable = tmp_path / "vlc.exe"
    executable.write_bytes(b"")
    monkeypatch.setattr(player_module, "_windows_screen_origin", lambda _screen: None)
    return VlcProcessPlayer(vlc_path=str(executable), monitor_interval=0)


def test_standalone_vlc_is_launched_with_normal_ui_and_loopback_control(tmp_path, monkeypatch):
    player = standalone_player(tmp_path, monkeypatch)
    process = FakeVlcProcess()
    launched = {}

    def fake_popen(command, cwd=None, **kwargs):
        launched["command"] = command
        launched["cwd"] = cwd
        launched.update(kwargs)
        return process

    monkeypatch.setattr(player_module.subprocess, "Popen", fake_popen)
    monkeypatch.setattr(player, "_wait_for_http", lambda *_args: {
        "state": "playing", "time": 0, "length": 120,
    })
    monkeypatch.setattr(player, "_request", lambda *_args, **_kwargs: {
        "state": "playing", "time": 0, "length": 120,
    })

    player.set_uri("http://media.example/movie.mp4")
    player.play()

    assert launched["command"][0].endswith("vlc.exe")
    assert "--extraintf=http" in launched["command"]
    assert "--http-host=127.0.0.1" in launched["command"]
    assert "--intf=qt" in launched["command"]
    assert "--embedded-video" in launched["command"]
    assert "--no-qt-system-tray" in launched["command"]
    assert "--no-qt-start-minimized" in launched["command"]
    assert "--no-qt-updates-notif" in launched["command"]
    assert "--no-qt-privacy-ask" in launched["command"]
    assert "--play-and-exit" in launched["command"]
    assert "--intf=dummy" not in launched["command"]
    assert launched["command"][-1] == "http://media.example/movie.mp4"
    assert player.snapshot().state.value == "PLAYING"
    player.close()


def test_playback_exit_logs_position_and_exit_code(tmp_path, monkeypatch, caplog):
    player = standalone_player(tmp_path, monkeypatch)
    process = FakeVlcProcess()
    monkeypatch.setattr(player_module.subprocess, "Popen", lambda *_args, **_kwargs: process)
    monkeypatch.setattr(player, "_wait_for_http", lambda *_args: {})
    monkeypatch.setattr(player, "_request", lambda *_args, **_kwargs: {
        "state": "playing", "time": 60, "length": 83,
        "stats": {"decodedvideo": 100, "displayedpictures": 0},
    })
    with caplog.at_level("INFO"):
        player.set_uri("http://media.example/movie.mp4")
        player.play()
        process.returncode = 7
        player.snapshot()
    assert "exit_code=7" in caplog.text
    assert "last_position_ms=60000" in caplog.text
    assert "duration_ms=83000" in caplog.text
    assert "displayedpictures" in caplog.text
    assert "window closed" not in caplog.text
    player.close()


def test_eof_retains_last_position_for_diagnostics(tmp_path, monkeypatch):
    player = standalone_player(tmp_path, monkeypatch)
    player._apply_status({'state': 'playing', 'time': 82, 'length': 83}, 0)
    player._apply_status({'state': 'stopped', 'time': 0, 'length': 0}, 0)
    assert player.snapshot().position_ms == 82000
    assert player.snapshot().duration_ms == 83000
    player.close()


def test_closing_vlc_window_stops_playback_but_keeps_receiver_media(tmp_path, monkeypatch):
    player = standalone_player(tmp_path, monkeypatch)
    process = FakeVlcProcess()
    monkeypatch.setattr(player_module.subprocess, "Popen", lambda *_args, **_kwargs: process)
    monkeypatch.setattr(player, "_wait_for_http", lambda *_args: {
        "state": "playing", "time": 5, "length": 120,
    })
    monkeypatch.setattr(player, "_request", lambda *_args, **_kwargs: {
        "state": "playing", "time": 5, "length": 120,
    })

    player.set_uri("http://media.example/movie.mp4")
    player.play()
    process.returncode = 0
    snapshot = player.snapshot()

    assert snapshot.state.value == "STOPPED"
    assert snapshot.uri == "http://media.example/movie.mp4"
    assert player._process is None
    player.close()


def test_dlna_stop_terminates_only_the_vlc_process(tmp_path, monkeypatch):
    player = standalone_player(tmp_path, monkeypatch)
    process = FakeVlcProcess()
    monkeypatch.setattr(player_module.subprocess, "Popen", lambda *_args, **_kwargs: process)
    monkeypatch.setattr(player, "_wait_for_http", lambda *_args: {
        "state": "playing", "time": 0, "length": 120,
    })
    monkeypatch.setattr(player, "_request", lambda *_args, **_kwargs: {
        "state": "playing", "time": 0, "length": 120,
    })

    player.set_uri("http://media.example/movie.mp4")
    player.play()
    player.stop()

    assert process.terminated is True
    assert player.snapshot().state.value == "STOPPED"
    assert player.snapshot().uri == "http://media.example/movie.mp4"
    player.close()
