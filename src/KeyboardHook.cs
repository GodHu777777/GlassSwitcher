using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace GlassSwitcher
{
    public enum SwitchAction
    {
        AppNext,
        AppPrev,
        WindowNext,
        WindowPrev,
        CloseSelected,
        Cancel,
        Commit
    }

    internal class KeyboardHook : IDisposable
    {
        private const ulong INJECTED_MAGIC = 0x47535731UL; // "GSW1"
        private const uint SCAN_TAB = 0x0F;
        private const uint SCAN_TILDE = 0x29;
        private const uint SCAN_Q = 0x10;
        private const uint WM_QUIT = 0x0012;

        private readonly Action<SwitchAction> _onAction;
        private readonly Thread _thread;
        private readonly ManualResetEvent _readyEvent = new ManualResetEvent(false);

        private NativeMethods.LowLevelKeyboardProc _proc;
        private IntPtr _hookId = IntPtr.Zero;
        private uint _threadId;

        private volatile bool _altDown;
        private volatile bool _shiftDown;
        private volatile int _activeMode; // 0 = None, 1 = AppMode, 2 = WinMode
        private volatile bool _disposed;

        public KeyboardHook(Action<SwitchAction> onAction)
        {
            _onAction = onAction;
            _thread = new Thread(HookThreadMain);
            _thread.IsBackground = true;
            _thread.Priority = ThreadPriority.Highest;
            _thread.Name = "GlassSwitcher_KeyboardHook";
            _thread.Start();
            _readyEvent.WaitOne(2000);
        }

        public void ResetActiveState()
        {
            _activeMode = 0;
        }

        private void HookThreadMain()
        {
            _threadId = NativeMethods.GetCurrentThreadId();
            _proc = new NativeMethods.LowLevelKeyboardProc(HookCallback);
            IntPtr hMod = NativeMethods.GetModuleHandle(null);
            _hookId = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _proc, hMod, 0);
            _readyEvent.Set();

            NativeMethods.MSG msg;
            while (NativeMethods.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
            }

            if (_hookId != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hookId);
                _hookId = IntPtr.Zero;
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0 || _disposed)
                return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);

            NativeMethods.KBDLLHOOKSTRUCT kb = (NativeMethods.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(NativeMethods.KBDLLHOOKSTRUCT));

            // Ignore our own synthetic menu-mask key events
            if ((kb.flags & NativeMethods.LLKHF_INJECTED) != 0 && kb.dwExtraInfo.ToUInt64() == INJECTED_MAGIC)
                return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);

            bool isUp = (kb.flags & NativeMethods.LLKHF_UP) != 0;
            bool isDown = !isUp;
            uint vk = kb.vkCode;
            uint scan = kb.scanCode & 0xFF;

            // Track Left Shift / Right Shift
            if (vk == NativeMethods.VK_LSHIFT || vk == NativeMethods.VK_RSHIFT || vk == NativeMethods.VK_SHIFT)
            {
                _shiftDown = isDown;
                return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            // Track Left Alt (primary macOS-style hold modifier)
            if (vk == NativeMethods.VK_LMENU)
            {
                _altDown = isDown;
                if (isUp && _activeMode != 0)
                {
                    _activeMode = 0;
                    // Send a harmless RControl tap to prevent target window from activating its Alt menu bar
                    SendMenuMaskKey();
                    _onAction(SwitchAction.Commit);
                }
                return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            // Safety check in case an Alt-up event was lost (e.g. UAC desktop switch)
            if (_altDown && (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LMENU) & 0x8000) == 0)
            {
                _altDown = false;
                if (_activeMode != 0)
                {
                    _activeMode = 0;
                    _onAction(SwitchAction.Commit);
                }
            }

            // Do not hijack Ctrl+Alt+Tab or Win+Alt+Tab
            bool ctrlDown = (NativeMethods.GetAsyncKeyState(0x11) & 0x8000) != 0;
            if (!_altDown || ctrlDown)
                return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);

            // Alt + Tab -> App Switcher
            if (scan == SCAN_TAB || vk == NativeMethods.VK_TAB)
            {
                if (isDown)
                {
                    _activeMode = 1;
                    _onAction(_shiftDown ? SwitchAction.AppPrev : SwitchAction.AppNext);
                }
                return new IntPtr(1);
            }

            // Alt + ~ (key above Tab, scan code 0x29)
            if (scan == SCAN_TILDE)
            {
                if (isDown)
                {
                    if (_activeMode == 1)
                    {
                        // Just like macOS: Cmd+Tab then ~ steps backwards
                        _onAction(SwitchAction.AppPrev);
                    }
                    else
                    {
                        // Switch windows within the active app
                        _activeMode = 2;
                        _onAction(_shiftDown ? SwitchAction.WindowPrev : SwitchAction.WindowNext);
                    }
                }
                return new IntPtr(1);
            }

            // While HUD is active, handle Q (close), Esc (cancel), and Arrow keys
            if (_activeMode != 0)
            {
                if (vk == NativeMethods.VK_ESCAPE)
                {
                    if (isDown)
                    {
                        _activeMode = 0;
                        SendMenuMaskKey();
                        _onAction(SwitchAction.Cancel);
                    }
                    return new IntPtr(1);
                }

                if (scan == SCAN_Q || vk == NativeMethods.VK_Q)
                {
                    if (isDown)
                    {
                        _onAction(SwitchAction.CloseSelected);
                    }
                    return new IntPtr(1);
                }

                if (vk == NativeMethods.VK_RIGHT || vk == NativeMethods.VK_DOWN)
                {
                    if (isDown)
                    {
                        _onAction(_activeMode == 1 ? SwitchAction.AppNext : SwitchAction.WindowNext);
                    }
                    return new IntPtr(1);
                }

                if (vk == NativeMethods.VK_LEFT || vk == NativeMethods.VK_UP)
                {
                    if (isDown)
                    {
                        _onAction(_activeMode == 1 ? SwitchAction.AppPrev : SwitchAction.WindowPrev);
                    }
                    return new IntPtr(1);
                }
            }

            return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        private static void SendMenuMaskKey()
        {
            NativeMethods.INPUT[] inputs = new NativeMethods.INPUT[2];
            inputs[0].type = NativeMethods.INPUT_KEYBOARD;
            inputs[0].U.ki.wVk = NativeMethods.VK_RCONTROL;
            inputs[0].U.ki.dwFlags = 0;
            inputs[0].U.ki.dwExtraInfo = new UIntPtr(INJECTED_MAGIC);

            inputs[1].type = NativeMethods.INPUT_KEYBOARD;
            inputs[1].U.ki.wVk = NativeMethods.VK_RCONTROL;
            inputs[1].U.ki.dwFlags = NativeMethods.KEYEVENTF_KEYUP;
            inputs[1].U.ki.dwExtraInfo = new UIntPtr(INJECTED_MAGIC);

            NativeMethods.SendInput(2, inputs, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_threadId != 0)
            {
                NativeMethods.PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            }
            try { _thread.Join(500); } catch { }
            _readyEvent.Dispose();
        }
    }
}
