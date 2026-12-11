"""Owned, centered dialogs for the Windows launcher."""

import ctypes
from ctypes import wintypes
from tkinter import Listbox, Toplevel, ttk


class MonitorInfo(ctypes.Structure):
    _fields_ = [("size", wintypes.DWORD), ("monitor", wintypes.RECT),
                ("work", wintypes.RECT), ("flags", wintypes.DWORD)]


def work_area(parent):
    user32 = ctypes.windll.user32
    nearest = user32.MonitorFromWindow
    nearest.argtypes = [wintypes.HWND, wintypes.DWORD]
    nearest.restype = wintypes.HANDLE
    info = MonitorInfo()
    info.size = ctypes.sizeof(info)
    monitor = nearest(parent.winfo_id(), 2)  # MONITOR_DEFAULTTONEAREST
    if user32.GetMonitorInfoW(wintypes.HANDLE(monitor), ctypes.byref(info)):
        r = info.work
        return r.left, r.top, r.right, r.bottom
    return 0, 0, parent.winfo_screenwidth(), parent.winfo_screenheight()


def center_over_parent(window, parent):
    parent.update_idletasks()
    left, top, right, bottom = work_area(parent)
    frame_width = frame_height = 0
    if window.winfo_ismapped():
        rect = wintypes.RECT()
        hwnd = wintypes.HWND(int(window.frame(), 0))
        if ctypes.windll.user32.GetWindowRect(hwnd, ctypes.byref(rect)):
            frame_width = rect.right - rect.left - window.winfo_width()
            frame_height = rect.bottom - rect.top - window.winfo_height()
    width = min(window.winfo_reqwidth(), right - left - frame_width)
    height = min(window.winfo_reqheight(), bottom - top - frame_height)
    outer_width, outer_height = width + frame_width, height + frame_height
    x = parent.winfo_rootx() + (parent.winfo_width() - outer_width) // 2
    y = parent.winfo_rooty() + (parent.winfo_height() - outer_height) // 2
    x = max(left, min(x, right - outer_width))
    y = max(top, min(y, bottom - outer_height))
    window.geometry(f"{width}x{height}+{x}+{y}")


class Modal(Toplevel):
    def __init__(self, parent, **options):
        super().__init__(parent, **options)
        super().withdraw()
        # Keep the native frame so Windows always exposes a title bar and close button.
        self.resizable(False, False)
        self.transient(parent)
        self.pending = None
        self.binding = None
        self.unmap_binding = None
        self.dismissed = False
        self.bind("<Escape>", lambda _: self.destroy())
        # A grab redirects outside clicks to the popup itself. A child's command
        # can destroy the popup before Tk reaches the toplevel binding.
        self.bind("<ButtonPress-1>", self.outside_click)
        script = self.bind("<ButtonPress-1>")
        self.bind("<ButtonPress-1>", f'if {{"%W" eq "{self}"}} {{\n{script}\n}}')
        self.protocol("WM_DELETE_WINDOW", self.destroy)

    def outside_click(self, event):
        x = event.x_root - self.winfo_rootx()
        y = event.y_root - self.winfo_rooty()
        if not (0 <= x < self.winfo_width() and 0 <= y < self.winfo_height()):
            self.destroy()
            return "break"

    def sync(self):
        parent = self.master
        center_over_parent(self, parent)
        self.pending = None

    def parent_configured(self, event):
        if event.widget is self.master and self.pending is None:
            self.pending = self.after_idle(self.sync)

    def show(self):
        if self.binding:
            self.lift()
            return
        try:
            self.update_idletasks()
            self.sync()
            self.deiconify()
            self.lift()
            self.attributes("-topmost", True)
            self.update_idletasks()
            self.sync()
            self.update_idletasks()
            self.binding = self.master.bind("<Configure>", self.parent_configured, add="+")
            self.unmap_binding = self.master.bind("<Unmap>", self.parent_hidden, add="+")
            if self.winfo_ismapped() and self.winfo_width() > 10 and self.winfo_height() > 10:
                self.grab_set()
            self.focus_force()
        except Exception:
            self.destroy()
            raise

    def parent_hidden(self, event):
        if event.widget is self.master:
            self.destroy()

    def withdraw(self):
        had_focus = self.focus_displayof() is not None
        self.grab_release()
        if self.binding:
            self.master.unbind("<Configure>", self.binding)
            self.binding = None
        if self.unmap_binding:
            self.master.unbind("<Unmap>", self.unmap_binding)
            self.unmap_binding = None
        if self.pending:
            self.after_cancel(self.pending)
            self.pending = None
        super().withdraw()
        self.master.focus_set()
        if had_focus and self.master.winfo_viewable() and self.master.focus_get() is None:
            self.master.focus_force()

    wm_withdraw = withdraw

    def destroy(self):
        if self.dismissed:
            return
        self.dismissed = True
        self.withdraw()
        super().destroy()


class RequiredModal(Modal):
    """Non-dismissible modal: only its own “completed” flow may close it."""

    def __init__(self, parent, **options):
        super().__init__(parent, **options)
        self.completed = False
        # Replace the dismissive bindings installed by Modal.
        self.bind("<Escape>", lambda _: "break")
        self.unbind("<ButtonPress-1>")
        self.protocol("WM_DELETE_WINDOW", lambda: None)

    def destroy(self):
        if not self.completed:
            return
        super().destroy()


def selection_list(parent, rows):
    frame = ttk.Frame(parent)
    frame.pack(fill="both", expand=True, padx=12, pady=6)
    items = Listbox(frame, height=rows, width=44, exportselection=False, activestyle="dotbox")
    scroll = ttk.Scrollbar(frame, command=items.yview)
    items.configure(yscrollcommand=scroll.set)
    scroll.pack(side="right", fill="y")
    items.pack(fill="both", expand=True)
    return items
