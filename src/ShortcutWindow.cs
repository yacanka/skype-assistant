using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SkypeAssistant
{
    internal sealed class ShortcutWindow : Form
    {
        internal const Keys Default = Keys.Control | Keys.Alt | Keys.F8;
        private const int HotkeyMessage = 0x0312;
        private int registeredId;
        private uint registeredModifiers;
        private IntPtr registeredWindow;
        internal Keys Current { get; private set; }
        internal event EventHandler Triggered;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr window, int id);

        internal static bool IsSupported(Keys shortcut)
        {
            Keys key = shortcut & Keys.KeyCode;
            return (shortcut & (Keys.Control | Keys.Alt)) != Keys.None &&
                (shortcut & ~(Keys.KeyCode | Keys.Control | Keys.Alt | Keys.Shift)) == Keys.None &&
                ((key >= Keys.A && key <= Keys.Z) || (key >= Keys.D0 && key <= Keys.D9) ||
                 (key >= Keys.F1 && key <= Keys.F24));
        }

        internal static string KeyLabel(Keys key)
        {
            return key >= Keys.D0 && key <= Keys.D9 ? ((int)(key - Keys.D0)).ToString() : key.ToString();
        }

        internal static string Label(Keys shortcut)
        {
            if (shortcut == Keys.None) return "Kısayol ayarlanmamış";
            var labels = new List<string>();
            if ((shortcut & Keys.Control) != 0) labels.Add("Ctrl");
            if ((shortcut & Keys.Alt) != 0) labels.Add("Alt");
            if ((shortcut & Keys.Shift) != 0) labels.Add("Shift");
            labels.Add(KeyLabel(shortcut & Keys.KeyCode));
            return String.Join("+", labels);
        }

        internal bool TrySet(Keys shortcut)
        {
            if (!IsSupported(shortcut)) return false;
            if (shortcut == Current) return true;
            const uint noRepeat = 0x4000;
            uint modifiers = 0;
            if ((shortcut & Keys.Alt) != 0) modifiers |= 1;
            if ((shortcut & Keys.Control) != 0) modifiers |= 2;
            if ((shortcut & Keys.Shift) != 0) modifiers |= 4;

            IntPtr window = Handle;
            int id = registeredId == 1 ? 2 : 1;
            if (!RegisterHotKey(window, id, noRepeat | modifiers, (uint)(shortcut & Keys.KeyCode))) return false;
            if (registeredId != 0 && !UnregisterHotKey(window, registeredId))
            {
                UnregisterHotKey(window, id);
                return false;
            }
            registeredWindow = window;
            registeredId = id;
            registeredModifiers = modifiers;
            Current = shortcut;
            return true;
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == HotkeyMessage && registeredId != 0 && message.WParam.ToInt32() == registeredId &&
                (message.LParam.ToInt64() & 0xffff) == registeredModifiers &&
                (message.LParam.ToInt64() >> 16) == (int)(Current & Keys.KeyCode) && Triggered != null)
                Triggered(this, EventArgs.Empty);
            base.WndProc(ref message);
        }

        protected override void OnHandleDestroyed(EventArgs args)
        {
            if (registeredWindow != IntPtr.Zero)
            {
                UnregisterHotKey(registeredWindow, registeredId);
                registeredWindow = IntPtr.Zero;
                registeredId = 0;
                Current = Keys.None;
            }
            base.OnHandleDestroyed(args);
        }
    }
}
