using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace DualAudio.Windows.App.Services;

/// <summary>
/// Minimal Win32 tray icon for WinUI 3 desktop app (system tray minimize/close behavior).
/// Uses Shell_NotifyIcon. No external dependencies.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const uint WM_APP_TRAY = 0x8000 + 1;
    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_COMMAND = 0x0111;
    private const int ID_TRAY_OPEN = 1001;
    private const int ID_TRAY_EXIT = 1002;
    private const uint MF_STRING = 0x00000000;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_NONOTIFY = 0x0080;
    private const uint TPM_RETURNCMD = 0x0100;
    private const int IMAGE_ICON = 1;
    private const uint LR_SHARED = 0x00008000;
    private const int IDI_APPLICATION = 32512;

    private readonly Window _window;
    private readonly IntPtr _hwnd;
    private readonly WndProcDelegate _newWndProc;
    private readonly IntPtr _oldWndProc;
    private bool _iconAdded;
    private bool _disposed;

    public event EventHandler? OpenRequested;
    public event EventHandler? ExitRequested;

    public TrayIconService(Window window)
    {
        _window = window;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        _newWndProc = WndProc;
        _oldWndProc = SetWindowLongPtr(_hwnd, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(_newWndProc));
    }

    public void Show()
    {
        if (_iconAdded) return;
        var data = new NOTIFYICONDATA();
        data.cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>();
        data.hWnd = _hwnd;
        data.uID = 1;
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        data.uCallbackMessage = WM_APP_TRAY;
        data.hIcon = LoadIcon(IntPtr.Zero, (IntPtr)IDI_APPLICATION);
        data.szTip = "DualAudio - running";
        _iconAdded = Shell_NotifyIcon(NIM_ADD, ref data);
    }

    public void Hide()
    {
        if (!_iconAdded) return;
        var data = new NOTIFYICONDATA();
        data.cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>();
        data.hWnd = _hwnd;
        data.uID = 1;
        Shell_NotifyIcon(NIM_DELETE, ref data);
        _iconAdded = false;
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_APP_TRAY)
        {
            uint l = (uint)(lParam.ToInt64() & 0xFFFF);
            if (l == WM_LBUTTONDBLCLK)
            {
                OpenRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (l == WM_RBUTTONUP)
            {
                ShowContextMenu();
            }
            return IntPtr.Zero;
        }
        if (msg == WM_COMMAND)
        {
            int id = (int)(wParam.ToInt64() & 0xFFFF);
            if (id == ID_TRAY_OPEN) { OpenRequested?.Invoke(this, EventArgs.Empty); return IntPtr.Zero; }
            if (id == ID_TRAY_EXIT) { ExitRequested?.Invoke(this, EventArgs.Empty); return IntPtr.Zero; }
        }

        return CallWindowProc(_oldWndProc, hWnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        IntPtr menu = CreatePopupMenu();
        AppendMenu(menu, MF_STRING, ID_TRAY_OPEN, "Open DualAudio");
        AppendMenu(menu, MF_STRING, ID_TRAY_EXIT, "Exit");
        GetCursorPos(out POINT pt);
        SetForegroundWindow(_hwnd);
        uint cmd = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, pt.X, pt.Y, _hwnd, IntPtr.Zero);
        DestroyMenu(menu);
        if (cmd == ID_TRAY_OPEN) OpenRequested?.Invoke(this, EventArgs.Empty);
        else if (cmd == ID_TRAY_EXIT) ExitRequested?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Hide();
        // Restore original wndproc.
        if (_oldWndProc != IntPtr.Zero)
        {
            SetWindowLongPtr(_hwnd, GWLP_WNDPROC, _oldWndProc);
        }
        GC.SuppressFinalize(this);
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    private const int GWLP_WNDPROC = -4;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, uint uIDNewItem, string lpNewItem);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);
}
