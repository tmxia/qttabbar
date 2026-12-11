//    This file is part of QTTabBar, a shell extension for Microsoft
//    Windows Explorer.
//
//    Win11Host: host the tab bar without a rebar.
//
//    Windows 11 24H2 (build 26100) and later no longer enumerate DeskBands:
//    the classic rebar (ReBarWindow32) that used to parent every toolband is
//    gone, so QTTabBarClass is never instantiated by Explorer and the top tab
//    bar simply does not exist. Upstream tracks this as indiff/qttabbar#483.
//
//    This class does the parenting Explorer used to do: create the tab bar
//    control, hand it the IWebBrowser2 site, then re-parent its window into
//    the Explorer frame ourselves and keep the geometry in sync.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using SHDocVw;
using QTTabBarLib.Interop;

namespace QTTabBarLib {
    internal static class Win11Host {

        private const int GWL_STYLE = -16;
        private const int WS_CHILD = 0x40000000;
        private const int WS_POPUP = unchecked((int)0x80000000);
        private const int WS_VISIBLE = 0x10000000;
        private const int WS_CLIPSIBLINGS = 0x04000000;
        private const int WS_CLIPCHILDREN = 0x02000000;

        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const uint SWP_FRAMECHANGED = 0x0020;

        private const int WM_SIZE = 0x0005;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hWnd);

        /// <summary>
        /// Frame window -> tracker, so a second attach on the same Explorer window is a no-op.
        /// Keyed by the frame, not by ShellTabWindowClass: Explorer recreates the tab window
        /// (new HWND) far more often than it creates a new frame, and keying by host let every
        /// re-attach build another band with its own copy of the three message hooks. Two bands
        /// on the same window means duplicate hook chains, duplicated bind actions and mouse
        /// messages landing on a window the user cannot see.
        /// </summary>
        private static readonly Dictionary<IntPtr, BarHost> hosts = new Dictionary<IntPtr, BarHost>();

        /// <summary>
        /// Escape hatch: create %APPDATA%\QTTabBar\disable_host to stop the host from
        /// touching Explorer at all. If a build ever wedges the shell, this is what the
        /// user drops in place instead of hunting through the registry.
        /// </summary>
        internal static bool Disabled {
            get {
                try {
                    string p = System.IO.Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "QTTabBar", "disable_host");
                    return System.IO.File.Exists(p);
                }
                catch {
                    return false;
                }
            }
        }

        internal static void Attach(IWebBrowser2 wb) {
            if (Disabled) {
                DiagLog.Write("host", "attach skipped: disable_host present");
                return;
            }
            IntPtr frame = (IntPtr)wb.HWND;
            DiagLog.Write("host", "Attach frame=" + frame + " class=" + ClassOf(frame) + " " + RectOf(frame));
            DumpTree(frame, 0);

            // If something (a Windhawk mod such as "Classic Explorerframe for 24H2 and
            // later", or a future shell build) has given the frame a real ReBarWindow32
            // again, Explorer hosts the deskband itself through the normal toolband path.
            // Standing down here is essential: two owners would double-parent the band,
            // and the classic path is the one QTTabBar was actually written against.
            IntPtr rebar = PInvoke.FindWindowEx(frame, IntPtr.Zero, "ReBarWindow32", null);
            if (rebar != IntPtr.Zero) {
                DiagLog.Write("host", "rebar present (" + rebar + "), letting Explorer host the deskband");
                return;
            }

            IntPtr host = FindHost(frame);
            if (host == IntPtr.Zero) {
                DiagLog.Write("host", "no host window found under frame " + frame + ", giving up");
                return;
            }
            BarHost existing;
            if (hosts.TryGetValue(frame, out existing)) {
                if (existing.Alive) {
                    existing.Reparent(host);
                    DiagLog.Write("host", "already hosted, re-layout on " + host);
                    existing.Layout();
                    return;
                }
                DiagLog.Write("host", "previous band for this frame is gone, rebuilding");
                existing.Dispose();
                hosts.Remove(frame);
            }

            QTTabBarClass bar = null;
            try {
                bar = new QTTabBarClass();
                bar.SetSite(new ExplorerSiteAdapter(wb));
                bar.ShowDW(true);
                DiagLog.Write("host", "SetSite/ShowDW done, band hwnd=" + bar.Handle);

                IntPtr bh = bar.Handle;
                int style = (int)PInvoke.GetWindowLongPtr(bh, GWL_STYLE).ToInt64();
                style = (style | WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS) & ~WS_POPUP;
                PInvoke.SetWindowLongPtr(bh, GWL_STYLE, (IntPtr)style);
                SetParent(bh, host);
                DiagLog.Write("host", "re-parented band " + bh + " -> host " + host + " (" + ClassOf(host) + ")");

                BarHost tracker = new BarHost(bar, host, frame);
                hosts[frame] = tracker;
                tracker.Layout();
                DiagLog.Write("host", "layout done: " + RectOf(bh) + " visible=" + PInvoke.IsWindowVisible(bh));
            }
            catch (Exception ex) {
                DiagLog.Write("host", "attach failed: " + ex);
                QTUtility2.MakeErrorLog(ex, "Win11Host.Attach");
            }
        }

        /// <summary>
        /// Explorer 24H2 keeps the browsing UI inside ShellTabWindowClass. Prefer it,
        /// fall back to the frame's client area so we still get something on screen.
        /// </summary>
        private static IntPtr FindHost(IntPtr frame) {
            IntPtr tab = IntPtr.Zero;
            IntPtr after = IntPtr.Zero;
            while ((after = PInvoke.FindWindowEx(frame, after, "ShellTabWindowClass", null)) != IntPtr.Zero) {
                tab = after;
                break;
            }
            // Deliberately no fallback to the frame itself: re-parenting into
            // CabinetWClass means living inside the window that also owns the
            // non-client area and the shell's own layout manager, which is how you
            // get an Explorer that stops repainting. If the shell tab window is not
            // there we simply log it and leave the machine alone.
            return tab;
        }

        private static bool treeDumped;

        private static void DumpTree(IntPtr parent, int depth) {
            // One dump per process is enough: the shell's window tree does not change
            // shape between windows, and flooding DiagLog buries the lines that matter.
            if (depth == 0) {
                if (treeDumped) return;
                treeDumped = true;
            }
            if (depth > 3) return;
            PInvoke.EnumChildWindows(parent, (hwnd, lparam) => {
                DiagLog.Write("host", new string(' ', depth * 2) + "child " + hwnd + " " + ClassOf(hwnd) + " " + RectOf(hwnd)
                    + " vis=" + PInvoke.IsWindowVisible(hwnd));
                DumpTree(hwnd, depth + 1);
                return true;
            }, IntPtr.Zero);
        }

        internal static string ClassOf(IntPtr hwnd) {
            return hwnd == IntPtr.Zero ? "(null)" : PInvoke.GetClassName(hwnd);
        }

        internal static string RectOf(IntPtr hwnd) {
            if (hwnd == IntPtr.Zero) return "(no rect)";
            try {
                RECT r;
                if (GetClientRect(hwnd, out r)) return "client=" + r.ToRectangle();
                return "win=" + PInvoke.GetWindowRect(hwnd);
            }
            catch {
                return "(rect failed)";
            }
        }

        /// <summary>
        /// Keeps the band glued to the top of its host and sizes it with the frame.
        /// </summary>
        private sealed class BarHost : NativeWindow {
            private readonly QTTabBarClass bar;
            private IntPtr host;
            private readonly IntPtr frame;
            private IntPtr content;
            private bool contentLooked;

            internal BarHost(QTTabBarClass bar, IntPtr host, IntPtr frame) {
                this.bar = bar;
                this.host = host;
                this.frame = frame;
                AssignHandle(host);
            }

            internal bool Alive {
                get {
                    try {
                        return bar != null && !bar.IsDisposed && bar.IsHandleCreated
                                && PInvoke.IsWindow(bar.Handle);
                    }
                    catch { return false; }
                }
            }

            /// <summary>Explorer recreated the tab window: move the band under the new one.</summary>
            internal void Reparent(IntPtr newHost) {
                try {
                    if (newHost == IntPtr.Zero || newHost == host) return;
                    if (!Alive) return;
                    SetParent(bar.Handle, newHost);
                    ReleaseHandle();
                    host = newHost;
                    AssignHandle(newHost);
                    content = IntPtr.Zero;
                    contentLooked = false;
                    pushLogged = false;
                    DiagLog.Write("host", "re-parented band " + bar.Handle + " -> new host " + newHost);
                }
                catch (Exception ex) {
                    DiagLog.Write("host", "reparent failed: " + ex);
                }
            }

            internal void Dispose() {
                try {
                    if (bar != null && !bar.IsDisposed) bar.Dispose();
                }
                catch { }
                try { ReleaseHandle(); } catch { }
            }

            internal void Layout() {
                try {
                    if (bar == null || bar.IsDisposed) return;
                    IntPtr bh = bar.Handle;
                    RECT r;
                    if (!GetClientRect(host, out r)) return;
                    int width = r.Width;
                    if (width <= 0) return;
                    int height = ScaledHeight();
                    PInvoke.SetWindowPos(bh, new IntPtr(1) /*HWND_TOP*/, 0, 0, width, height,
                        SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_FRAMECHANGED);
                    PInvoke.ShowWindow(bh, 5 /*SW_SHOW*/);

                    // Moving the raw HWND is not enough. The control was created as a
                    // WS_POPUP deskband window, and turning it into a child with SetParent
                    // never delivers the WM_SIZE WinForms uses to update its own bounds, so
                    // the managed size stays at its design-time value (observed: 150x32)
                    // and the docked tab strip inside is laid out to 0x0 - the band has a
                    // healthy window rect, reports visible, and paints nothing.
                    if(bar.Width != width || bar.Height != height) {
                        bar.Size = new Size(width, height);
                        bar.PerformLayout();
                    }
                    PushContentDown(width, height, r.Height);
                    DiagLog.Write("host", "layout " + width + "x" + height + " -> " + RectOf(bh)
                            + " bandSize=" + bar.Width + "x" + bar.Height);
                    bar.DiagLayout("after host layout");
                }
                catch (Exception ex) {
                    DiagLog.Write("host", "layout failed: " + ex);
                }
            }

            /// <summary>
            /// Moves the shell's own content down so the band does not sit on top of the
            /// address bar. Explorer re-lays-out its children on every size change, so this
            /// has to be re-applied from WM_SIZE rather than done once.
            /// </summary>
            private bool pushLogged;

            private void PushContentDown(int width, int height, int hostHeight) {
                try {
                    if (!contentLooked) {
                        contentLooked = true;
                        content = PInvoke.FindWindowEx(host, IntPtr.Zero, "DUIViewWndClassName", null);
                        DiagLog.Write("host", "content window = " + content + " (" + ClassOf(content) + ")");
                    }
                    if (content == IntPtr.Zero) return;
                    int newHeight = hostHeight - height;
                    if (newHeight <= 0) return;
                    PInvoke.SetWindowPos(content, IntPtr.Zero, 0, height, width, newHeight,
                        SWP_NOACTIVATE | SWP_NOZORDER);
                    if (!pushLogged) {
                        pushLogged = true;
                        DiagLog.Write("host", "content pushed to y=" + height + " size=" + width + "x" + newHeight
                                + " -> now " + RectOf(content));
                    }
                }
                catch (Exception ex) {
                    DiagLog.Write("host", "push content failed: " + ex);
                }
            }

            private int ScaledHeight() {
                double scale = 1.0;
                try {
                    uint dpi = GetDpiForWindow(host);
                    if (dpi >= 96) scale = dpi / 96.0;
                }
                catch {
                    // GetDpiForWindow is Windows 10 1607+; on anything older the catch keeps 1.0
                }
                int h = (int)Math.Round(26 * scale);
                return h < 20 ? 20 : h;
            }

            protected override void WndProc(ref Message m) {
                if (m.Msg == WM_SIZE) {
                    Layout();
                }
                base.WndProc(ref m);
            }
        }
    }
}