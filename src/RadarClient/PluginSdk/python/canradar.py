"""CAN 管制客户端 Python 插件 SDK，使用标准库。"""

import json
import queue
import runpy
import sys
import threading
import traceback
from concurrent.futures import Future
from pathlib import Path

_wire = sys.stdout
_stop = object()


class Plugin:
    def __init__(self):
        self._handlers = {}
        self._events = queue.Queue(maxsize=256)
        self._pending = {}
        self._lock = threading.RLock()
        self._sequence = 0
        self._running = False

    def _send(self, packet):
        with self._lock:
            _wire.write(json.dumps(packet, ensure_ascii=False, allow_nan=False, separators=(",", ":")) + "\n")
            _wire.flush()

    def on(self, event):
        """注册事件回调；回调接收一个 JSON 数据参数。"""
        def register(handler):
            with self._lock:
                self._handlers.setdefault(event, []).append(handler)
                if self._running:
                    self._subscribe()
            return handler
        return register

    def _subscribe(self):
        self._send({"type": "subscribe", "events": list(self._handlers)})

    def call(self, method, **args):
        """调用宿主，返回 JSON 值。宿主拒绝或超时时抛出异常。"""
        with self._lock:
            if not self._running:
                raise RuntimeError("请在 ready 或其他事件回调中调用宿主。")
            self._sequence += 1
            request_id = self._sequence
            future = Future()
            self._pending[request_id] = future
        try:
            self._send({"type": "call", "id": request_id, "method": method, "args": args})
            return future.result(timeout=12)
        finally:
            with self._lock:
                self._pending.pop(request_id, None)

    def _read(self):
        try:
            for raw in sys.stdin:
                packet = json.loads(raw)
                if packet["type"] == "shutdown":
                    break
                if packet["type"] == "result":
                    with self._lock:
                        future = self._pending.pop(packet["id"], None)
                        if future is not None:
                            if "error" in packet:
                                future.set_exception(RuntimeError(packet["error"]))
                            else:
                                future.set_result(packet.get("result"))
                elif packet["type"] == "event":
                    self._events.put_nowait((packet["name"], packet.get("data")))
        except Exception:
            traceback.print_exc(file=sys.stderr)
        finally:
            with self._lock:
                self._running = False
                for future in self._pending.values():
                    future.set_exception(RuntimeError("插件与宿主的连接已关闭。"))
                self._pending.clear()
            while True:
                try:
                    self._events.put_nowait(_stop)
                    break
                except queue.Full:
                    self._events.get_nowait()

    def run(self):
        """订阅事件并进入主循环。普通 print() 会显示在宿主的插件日志。"""
        with self._lock:
            if self._running:
                raise RuntimeError("插件事件循环已经启动。")
            self._running = True
            self._subscribe()
        threading.Thread(target=self._read, name="CAN-插件通信", daemon=True).start()
        while True:
            item = self._events.get()
            if item is _stop:
                return
            name, payload = item
            for handler in tuple(self._handlers.get(name, ())):
                try:
                    handler(payload)
                except Exception:
                    traceback.print_exc(file=sys.stderr)


if __name__ == "__main__":
    entry = Path(sys.argv[1]).resolve()
    sys.modules["canradar"] = sys.modules[__name__]
    sys.stdout = sys.stderr
    sys.path.insert(0, str(entry.parent))
    sys.argv = [str(entry)]
    runpy.run_path(str(entry), run_name="__main__")
