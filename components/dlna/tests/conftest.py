import copy
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from receiver import Player, PlayerSnapshot, TransportState


class FakePlayer(Player):
    def __init__(self):
        self.state = PlayerSnapshot(volume=25)
        self.listeners = []
        self.closed = False

    def add_listener(self, listener):
        self.listeners.append(listener)

    def _notify(self):
        for listener in self.listeners:
            listener()

    def snapshot(self):
        return copy.copy(self.state)

    def set_uri(self, uri, metadata="", title=""):
        self.state.uri = uri
        self.state.metadata = metadata
        self.state.title = title
        self.state.state = TransportState.STOPPED
        self._notify()

    def play(self):
        self.state.state = TransportState.PLAYING
        self._notify()

    def pause(self):
        self.state.state = TransportState.PAUSED_PLAYBACK
        self._notify()

    def stop(self):
        self.state.state = TransportState.STOPPED
        self._notify()

    def seek(self, milliseconds):
        self.state.position_ms = milliseconds
        self._notify()

    def set_volume(self, volume):
        self.state.volume = volume
        self._notify()

    def set_mute(self, muted):
        self.state.muted = muted
        self._notify()

    def close(self):
        self.closed = True
