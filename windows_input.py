"""Listen for push-to-talk and send Unicode text to the focused Windows editor."""

import ctypes as c
from ctypes import wintypes as w


user32 = c.WinDLL("user32", use_last_error=True)
kernel32 = c.WinDLL("kernel32", use_last_error=True)
ULONG_PTR = w.WPARAM
HOOK_PROC = c.WINFUNCTYPE(w.LPARAM, c.c_int, w.WPARAM, w.LPARAM)


class KeyboardEvent(c.Structure):
    _fields_ = [("vkCode", w.DWORD), ("scanCode", w.DWORD), ("flags", w.DWORD),
                ("time", w.DWORD), ("extraInfo", ULONG_PTR)]


class GuiThreadInfo(c.Structure):
    _fields_ = [("size", w.DWORD), ("flags", w.DWORD), ("active", w.HWND),
                ("focus", w.HWND), ("capture", w.HWND), ("menuOwner", w.HWND),
                ("moveSize", w.HWND), ("caret", w.HWND), ("caretRect", w.RECT)]


class MouseInput(c.Structure):
    _fields_ = [("x", w.LONG), ("y", w.LONG), ("data", w.DWORD), ("flags", w.DWORD),
                ("time", w.DWORD), ("extraInfo", ULONG_PTR)]


class KeyboardInput(c.Structure):
    _fields_ = [("key", w.WORD), ("scan", w.WORD), ("flags", w.DWORD),
                ("time", w.DWORD), ("extraInfo", ULONG_PTR)]


class InputPayload(c.Union):
    _fields_ = [("mouse", MouseInput), ("keyboard", KeyboardInput)]


class Input(c.Structure):
    _fields_ = [("kind", w.DWORD), ("payload", InputPayload)]


user32.GetForegroundWindow.restype = w.HWND
user32.GetGUIThreadInfo.argtypes = (w.DWORD, c.POINTER(GuiThreadInfo))
user32.GetAsyncKeyState.argtypes = (c.c_int,)
user32.GetAsyncKeyState.restype = w.SHORT
user32.SetWindowsHookExW.argtypes = (c.c_int, HOOK_PROC, w.HMODULE, w.DWORD)
user32.SetWindowsHookExW.restype = w.HHOOK
user32.CallNextHookEx.argtypes = (w.HHOOK, c.c_int, w.WPARAM, w.LPARAM)
user32.CallNextHookEx.restype = w.LPARAM
user32.UnhookWindowsHookEx.argtypes = (w.HHOOK,)
user32.SendInput.argtypes = (w.UINT, c.POINTER(Input), c.c_int)
user32.SendInput.restype = w.UINT
kernel32.GetModuleHandleW.argtypes = (w.LPCWSTR,)
kernel32.GetModuleHandleW.restype = w.HMODULE

CONTROL, ALT, SHIFT, SPACE = 0x11, 0x12, 0x10, 0x20
LEFT_WIN, RIGHT_WIN = 0x5B, 0x5C


def held(key):
    return bool(user32.GetAsyncKeyState(key) & 0x8000)


def modifiers_held():
    return any(held(key) for key in (CONTROL, ALT, SHIFT, LEFT_WIN, RIGHT_WIN))


def focused_editor():
    window = user32.GetForegroundWindow()
    info = GuiThreadInfo(size=c.sizeof(GuiThreadInfo))
    if not window or not user32.GetGUIThreadInfo(0, c.byref(info)) or info.active != window:
        return None
    return window, info.focus


def send_text(text):
    encoded = text.encode("utf-16-le")
    events = (Input * len(encoded))()
    for offset in range(0, len(encoded), 2):
        unit = int.from_bytes(encoded[offset:offset + 2], "little")
        events[offset] = Input(1, InputPayload(keyboard=KeyboardInput(0, unit, 0x0004)))
        events[offset + 1] = Input(1, InputPayload(keyboard=KeyboardInput(0, unit, 0x0006)))
    return user32.SendInput(len(events), events, c.sizeof(Input)) == len(events)


class PushToTalk:
    def __init__(self, events):
        self.enabled = False
        self._events = events
        self._captured = False
        self._callback = HOOK_PROC(self._handle)
        self._handle_id = user32.SetWindowsHookExW(13, self._callback, kernel32.GetModuleHandleW(None), 0)
        if not self._handle_id:
            raise c.WinError(c.get_last_error())

    def _handle(self, code, message, data):
        if code >= 0:
            key = c.cast(data, c.POINTER(KeyboardEvent)).contents
            if key.vkCode == SPACE and not key.flags & 0x10:
                if message in (0x100, 0x104):
                    if self._captured:
                        return 1
                    if self.enabled and held(CONTROL) and held(ALT) and not any(held(k) for k in (SHIFT, LEFT_WIN, RIGHT_WIN)):
                        self._captured = True
                        self._events.put(("start", focused_editor()))
                        return 1
                elif message in (0x101, 0x105) and self._captured:
                    self._captured = False
                    self._events.put(("stop", None))
                    return 1
        return user32.CallNextHookEx(None, code, message, data)

    def close(self):
        user32.UnhookWindowsHookEx(self._handle_id)
