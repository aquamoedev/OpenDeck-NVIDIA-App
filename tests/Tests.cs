using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;

namespace NvidiaDeck
{
    internal static class Tests
    {
        static void Check(bool condition, string description)
        {
            if (!condition) throw new Exception(description);
        }

        static void TestControls()
        {
            var serializer = new JavaScriptSerializer();
            var calls = new List<string>();
            var states = new Dictionary<string, int>();
            var alerts = new List<string>();
            bool failInput = false;
            var controls = new Controls(action => {
                if (failInput) throw new InvalidOperationException("Simulated input failure");
                calls.Add(action);
            }, data => {
                var message = serializer.Deserialize<Dictionary<string, object>>(serializer.Serialize(data));
                string context = (string)message["context"];
                if ((string)message["event"] == "showAlert") alerts.Add(context);
                else states[context] = (int)((Dictionary<string, object>)message["payload"])["state"];
            });
            controls.Handle("willAppear", Controls.Record, "a");
            controls.Handle("willAppear", Controls.Record, "b");
            Check(states["a"] == 2 && states["b"] == 2, "Initial status unknown");
            controls.Observe(0, false);
            Check(states["a"] == 0 && states["b"] == 0, "Idle state");
            controls.Handle("keyDown", Controls.Record, "a");
            controls.Handle("keyDown", Controls.Record, "a");
            controls.Handle("keyUp", Controls.Record, "a");
            controls.Observe(0, false);
            Check(calls.Count == 1 && states["a"] == 2, "Held key runs once and stale reply is ignored");
            controls.Observe(controls.Generation, true);
            Check(states["a"] == 1 && states["b"] == 1, "Both buttons show the verified recording");
            controls.Handle("keyDown", Controls.Record, "a");
            controls.Handle("keyUp", Controls.Record, "a");
            controls.Observe(controls.Generation, false);
            Check(calls.Count == 2 && states["b"] == 0, "Same button stops recording");
            controls.Handle("willDisappear", Controls.Record, "a");
            states.Remove("a");
            controls.Observe(controls.Generation, true);
            Check(!states.ContainsKey("a") && states["b"] == 1, "External start and hidden key");
            controls.Handle("willAppear", Controls.Record, "a");
            Check(states["a"] == 1, "Page switch restores state");
            failInput = true;
            controls.Handle("keyDown", Controls.Record, "b");
            Check(alerts.SequenceEqual(new[]{"b"}) && states["a"] == 1, "Input failure preserves confirmed state");
            controls.Observe(controls.Generation, null);
            Check(states["a"] == 2 && states["b"] == 2, "Status unavailable");
            failInput = false;
            foreach (string action in new[]{ Controls.Overlay, Controls.Screenshot })
            {
                controls.Handle("keyDown", action, "c");
                controls.Handle("keyUp", action, "c");
            }
            Check(calls.SequenceEqual(new[]{Controls.Record, Controls.Record, Controls.Overlay, Controls.Screenshot}), "Shortcut dispatch");
        }

        static void TestKeys()
        {
            var values = new Dictionary<string, object>();
            Func<string, object> get = k => values.ContainsKey(k) ? values[k] : null;
            Check(Hotkeys.Decode(get, "Test", 0x78).SequenceEqual(new[]{0x12, 0x78}), "Default shortcut");
            values["TestCount"] = BitConverter.GetBytes(1);
            values["Test0"] = BitConverter.GetBytes(0x7d);
            values["Test1"] = 0x78;
            Check(Hotkeys.Decode(get, "Test", 0x78).SequenceEqual(new[]{0x7d}), "Remapped F14 ignores stale slots");
            values["TestCount"] = 3;
            values["Test0"] = 17;
            values["Test1"] = 18;
            values["Test2"] = 90;
            Check(Hotkeys.Decode(get, "Test", 0).SequenceEqual(new[]{17,18,90}), "Ctrl+Alt+Z");
            values["TestCount"] = 0;
            try { Hotkeys.Decode(get, "Test", 0x78); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Disabled shortcut was accepted");
        }

        public static int Main()
        {
            TestControls();
            TestKeys();
            StatusFixture.Run();
            Console.WriteLine("Passed action, icon state, stale response, failure and key binding tests.");
            return 0;
        }
    }
}
