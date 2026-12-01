// LinPulse – the few X11 calls Avalonia doesn't expose: keep the dashboard below other windows,
// on every workspace, out of the taskbar, and let clicks pass through to the desktop.
// Works on X11 sessions and on Wayland sessions through XWayland (Avalonia uses X11 on Linux).
using System;
using System.Runtime.InteropServices;

namespace LinPulse;

static class X11
{
    const string LibX11 = "libX11.so.6", LibXfixes = "libXfixes.so.3";
    [DllImport(LibX11)] static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport(LibX11)] static extern IntPtr XDefaultRootWindow(IntPtr dpy);
    [DllImport(LibX11)] static extern IntPtr XInternAtom(IntPtr dpy, string name, bool onlyIfExists);
    [DllImport(LibX11)] static extern int XSendEvent(IntPtr dpy, IntPtr w, bool propagate, IntPtr mask, byte[] ev);
    [DllImport(LibX11)] static extern int XFlush(IntPtr dpy);
    [DllImport(LibXfixes)] static extern IntPtr XFixesCreateRegion(IntPtr dpy, IntPtr rects, int n);
    [DllImport(LibXfixes)] static extern void XFixesSetWindowShapeRegion(IntPtr dpy, IntPtr w, int kind, int x, int y, IntPtr region);
    [DllImport(LibXfixes)] static extern void XFixesDestroyRegion(IntPtr dpy, IntPtr region);

    static IntPtr _dpy;
    static IntPtr Dpy => _dpy != IntPtr.Zero ? _dpy : (_dpy = XOpenDisplay(IntPtr.Zero));

    /// _NET_WM_STATE change request (EWMH): action 0 = remove, 1 = add.
    static void State(IntPtr win, bool add, string a1, string? a2 = null)
    {
        var dpy = Dpy; if (dpy == IntPtr.Zero) return;
        var ev = new byte[192];
        void L(int off, long v) => BitConverter.GetBytes(v).CopyTo(ev, off);
        BitConverter.GetBytes(33).CopyTo(ev, 0);                 // ClientMessage
        BitConverter.GetBytes(1).CopyTo(ev, 16);                 // send_event
        L(24, dpy.ToInt64());
        L(32, win.ToInt64());
        L(40, XInternAtom(dpy, "_NET_WM_STATE", false).ToInt64());
        BitConverter.GetBytes(32).CopyTo(ev, 48);                // format
        L(56, add ? 1 : 0);
        L(64, XInternAtom(dpy, a1, false).ToInt64());
        L(72, a2 != null ? XInternAtom(dpy, a2, false).ToInt64() : 0);
        L(80, 1);                                               // source: normal application
        const long SubstructureNotify = 1 << 19, SubstructureRedirect = 1 << 20;
        XSendEvent(dpy, XDefaultRootWindow(dpy), false, new IntPtr(SubstructureNotify | SubstructureRedirect), ev);
    }

    public static void Apply(IntPtr win, bool below, bool clickThrough)
    {
        try
        {
            var dpy = Dpy; if (dpy == IntPtr.Zero || win == IntPtr.Zero) return;
            State(win, true, "_NET_WM_STATE_SKIP_TASKBAR", "_NET_WM_STATE_SKIP_PAGER");
            State(win, true, "_NET_WM_STATE_STICKY");
            State(win, below, "_NET_WM_STATE_BELOW");
            State(win, !below, "_NET_WM_STATE_ABOVE");
            // Empty input shape = every click goes to whatever is underneath; None restores normal input.
            if (clickThrough)
            {
                var region = XFixesCreateRegion(dpy, IntPtr.Zero, 0);
                XFixesSetWindowShapeRegion(dpy, win, 2 /* ShapeInput */, 0, 0, region);
                XFixesDestroyRegion(dpy, region);
            }
            else XFixesSetWindowShapeRegion(dpy, win, 2, 0, 0, IntPtr.Zero);
            XFlush(dpy);
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }
}
