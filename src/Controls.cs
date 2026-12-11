using System;
using System.Collections.Generic;

namespace NvidiaDeck
{
    internal sealed class Controls
    {
        internal const string Overlay = "com.local.nvidiaapp.overlay";
        internal const string Screenshot = "com.local.nvidiaapp.screenshot";
        internal const string Record = "com.local.nvidiaapp.record";
        internal const int Unknown = 2;
        readonly Action<string> press;
        readonly Action<object> send;
        readonly HashSet<string> held = new HashSet<string>();
        readonly HashSet<string> recordButtons = new HashSet<string>();
        int state = Unknown;
        internal long Generation { get; private set; }
        internal bool NeedsStatus { get { return recordButtons.Count != 0; } }

        internal Controls(Action<string> press, Action<object> send)
        {
            this.press = press;
            this.send = send;
        }

        void Paint(string context)
        {
            send(new { @event = "setState", context = context, payload = new { state = state } });
        }

        void SetState(int next)
        {
            if (state == next) return;
            state = next;
            foreach (string context in recordButtons) Paint(context);
        }

        internal void Observe(long generation, bool? active)
        {
            if (generation == Generation && NeedsStatus)
                SetState(active.HasValue ? (active.Value ? 1 : 0) : Unknown);
        }

        internal void Handle(string evt, string action, string context)
        {
            if (String.IsNullOrEmpty(context) || (action != Record && action != Screenshot && action != Overlay)) return;
            switch (evt)
            {
                case "willAppear":
                    if (action == Record && recordButtons.Add(context)) Paint(context);
                    return;
                case "willDisappear":
                    held.Remove(context);
                    if (recordButtons.Remove(context) && !NeedsStatus)
                    {
                        Generation++;
                        state = Unknown;
                    }
                    return;
                case "keyUp": held.Remove(context); return;
                case "keyDown": break;
                default: return;
            }
            if (!held.Add(context)) return;
            try { press(action); }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.Message);
                send(new { @event = "showAlert", context = context });
                return;
            }
            if (action == Record)
            {
                recordButtons.Add(context);
                Generation++; // Ignore a sample started before this hotkey was sent.
                SetState(Unknown);
            }
        }
    }
}
