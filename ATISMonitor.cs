using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using vatsys;

namespace ATISPlugin
{
    // What was last put on AFV for one ATIS: where the VSCS has to listen to hear it.
    internal sealed class OnAirATIS
    {
        public OnAirATIS(int index, string callsign, uint frequency, Coordinate location)
        {
            Index = index;
            Callsign = callsign;
            Frequency = frequency;
            Location = location;
        }

        public int Index { get; }
        public string Callsign { get; }
        public uint Frequency { get; }
        public Coordinate Location { get; }
    }

    // One Monitor button per ATIS on air, on the VSCS Setup page in place of vatSys's single Monitor ATIS button.
    //
    // vatSys has one ATIS monitor: a receive-only VSCS frequency it sets up for the first ATIS (index 0) only, so the
    // second, third and fourth ATIS can't be heard. Each button here points that monitor at its own ATIS and turns it
    // on; pressed again, it turns it off. There is only one monitor, so one ATIS is heard at a time: pressing
    // another button moves the monitor across.
    //
    // vatSys replaces the monitor with the first ATIS's whenever that ATIS is updated, so the monitor is checked
    // several times a second and put back. Everything of vatSys's used here is internal, so it's reached by
    // reflection: if any of it is missing (a vatSys update), the buttons stay away and vatSys's own button is left.
    internal sealed class ATISMonitor : IDisposable
    {
        // The ATIS on AFV, by index, set once vatSys has taken the audio and cleared when it's removed.
        public static ConcurrentDictionary<int, OnAirATIS> OnAir { get; } = new ConcurrentDictionary<int, OnAirATIS>();

        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

        private static readonly Assembly VatSys = typeof(Audio).Assembly;
        private static readonly FieldInfo VSCSWindowField = typeof(MMI).GetField("VSCSWindow", Any);
        private static readonly Type PanelType = VatSys.GetType("vatsys.VSCSControlDX");
        private static readonly FieldInfo PageField = PanelType?.GetField("currentPageType", Any);
        private static readonly FieldInfo ButtonSizeField = PanelType?.GetField("buttonSize", Any);
        private static readonly FieldInfo ButtonPaddingField = PanelType?.GetField("buttonPadding", Any);
        private static readonly FieldInfo LockoutField = PanelType?.GetField("controlLockout", Any);
        private static readonly PropertyInfo MonitorProperty = typeof(Audio).GetProperty("VSCSATISMonitor", Any);
        private static readonly MethodInfo MonitorSetter = MonitorProperty?.GetSetMethod(true);
        private static readonly ConstructorInfo FrequencyConstructor = typeof(VSCSFrequency).GetConstructor(Any, null, new[] { typeof(string), typeof(uint) }, null);
        private static readonly PropertyInfo StationTransceiversProperty = typeof(VSCSFrequency).GetProperty("StationTransceivers", Any);
        private static readonly MethodInfo UpdateFrequencies = typeof(AFV).GetMethod("UpdateFrequencies", Any, null, Type.EmptyTypes, null);

        // The cells the buttons take on the Setup page, as (column, row) from the page's first column. vatSys's
        // Monitor ATIS button is the first; the rest are free on that page and inside the three columns it already
        // uses, so the VSCS needs no more room.
        private static readonly Point[] Cells = { new Point(0, 3), new Point(1, 3), new Point(2, 3), new Point(2, 2) };

        private readonly Timer Timer = new Timer { Interval = 250 };
        private readonly Func<int, ATISControl> GetATIS;
        private readonly List<VSCSButton> Buttons = new List<VSCSButton>();
        private Control Panel;
        private bool Failed;

        // The ATIS being monitored, or -1 when none is.
        private int Monitored = -1;

        // The monitor frequency made here, so it can be taken away again. vatSys's own is left to vatSys.
        private VSCSFrequency Made;

        public ATISMonitor(Func<int, ATISControl> getATIS)
        {
            GetATIS = getATIS;
            Timer.Tick += (s, e) => Sync();
        }

        private static bool Available =>
            VSCSWindowField != null && PanelType != null && PageField != null && ButtonSizeField != null &&
            ButtonPaddingField != null && MonitorProperty != null && MonitorSetter != null &&
            FrequencyConstructor != null && StationTransceiversProperty != null && UpdateFrequencies != null;

        public void Start()
        {
            if (!Available) return;

            Timer.Start();
        }

        private static VSCSFrequency CurrentMonitor
        {
            get => Audio.VSCSATISMonitor;
            set => MonitorSetter.Invoke(null, new object[] { value });
        }

        // The ATIS on air, in order. Broadcasting is checked too, as one being stopped may still be listed.
        private List<OnAirATIS> OnAirNow()
        {
            var list = new List<OnAirATIS>();

            for (int index = 0; index < 4; index++)
            {
                if (!OnAir.TryGetValue(index, out var onAir)) continue;

                var atis = GetATIS(index);

                if (atis == null || !atis.Broadcasting) continue;

                list.Add(onAir);
            }

            return list;
        }

        private void Sync()
        {
            if (Failed) return;

            try
            {
                var onAir = OnAirNow();

                KeepMonitor(onAir);

                ShowButtons(onAir);
            }
            catch (Exception ex)
            {
                // Never let it get in the way of anything else: take the buttons away and leave vatSys's.
                Failed = true;
                Timer.Stop();
                RemoveButtons();
                Errors.Add(new Exception($"Could not show the ATIS monitor buttons: {ex.Message}"), Plugin.DisplayName);
            }
        }

        // Keeps the monitor on the ATIS chosen, or stops it once that ATIS has gone off air.
        private void KeepMonitor(List<OnAirATIS> onAir)
        {
            if (Monitored >= 0)
            {
                var chosen = onAir.FirstOrDefault(x => x.Index == Monitored);

                if (chosen == null)
                {
                    StopMonitoring();
                }
                else
                {
                    MonitorOn(chosen);
                }
            }

            // Nothing of the plugin's on air: don't leave vatSys's button pointing at a monitor made here.
            if (Monitored < 0 && Made != null && !onAir.Any(x => x.Frequency == Made.Frequency) && CurrentMonitor == Made)
            {
                CurrentMonitor = null;
                Made = null;
                UpdateFrequencies.Invoke(null, null);
            }
        }

        private void MonitorOn(OnAirATIS atis)
        {
            var current = CurrentMonitor;

            if (current != null && current.Frequency == atis.Frequency)
            {
                // Already there, as vatSys sets up for the first ATIS, or put back after vatSys replaced it.
                if (!current.Receive) current.Receive = true;
                return;
            }

            var frequency = (VSCSFrequency)FrequencyConstructor.Invoke(new object[] { atis.Callsign + " ATIS", atis.Frequency });

            // A single transceiver at the ATIS, as vatSys sets up for its own monitor.
            var transceivers = (IList)Activator.CreateInstance(StationTransceiversProperty.PropertyType);
            var transceiverType = StationTransceiversProperty.PropertyType.GetGenericArguments()[0];
            var transceiver = Activator.CreateInstance(transceiverType);
            transceiverType.GetProperty("HeightAglM").SetValue(transceiver, 100.0);
            transceiverType.GetProperty("LatDeg").SetValue(transceiver, atis.Location.Latitude);
            transceiverType.GetProperty("LonDeg").SetValue(transceiver, atis.Location.Longitude);
            transceivers.Add(transceiver);
            StationTransceiversProperty.SetValue(frequency, transceivers);

            CurrentMonitor = frequency;
            Made = frequency;

            // Turned on once it's the monitor, so vatSys hears of it and updates its transceivers.
            frequency.Receive = true;
        }

        private void StopMonitoring()
        {
            Monitored = -1;

            var current = CurrentMonitor;

            if (current != null && current.Receive) current.Receive = false;
        }

        private void Button_Pressed(int index)
        {
            if (Failed) return;

            try
            {
                if (Monitored == index)
                {
                    StopMonitoring();
                }
                else
                {
                    var atis = OnAirNow().FirstOrDefault(x => x.Index == index);

                    if (atis == null) return;

                    Monitored = index;
                    MonitorOn(atis);
                }
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception($"Could not monitor the ATIS: {ex.Message}"), Plugin.DisplayName);
            }

            Sync();
        }

        private Control FindPanel()
        {
            if (!(VSCSWindowField.GetValue(null) is Form window) || window.IsDisposed) return null;

            foreach (Control control in window.Controls)
            {
                if (control.GetType() == PanelType) return control;
            }

            return null;
        }

        private void ShowButtons(List<OnAirATIS> onAir)
        {
            var panel = FindPanel();

            if (panel == null || panel.IsDisposed)
            {
                RemoveButtons();
                return;
            }

            if (panel != Panel)
            {
                RemoveButtons();
                Panel = panel;
            }

            bool setupPage = PageField.GetValue(panel)?.ToString() == "Setup";
            int shown = setupPage ? Math.Min(onAir.Count, Cells.Length) : 0;

            while (Buttons.Count < shown)
            {
                var button = new VSCSButton { Visible = false };
                button.Pressed += (s, e) => { if (button.Tag is int index) Button_Pressed(index); };
                Buttons.Add(button);
                panel.Controls.Add(button);
            }

            if (shown == 0)
            {
                foreach (var button in Buttons) button.Visible = false;
                return;
            }

            var size = ButtonSizeField.GetValue(panel);
            int width = Convert.ToInt32(size.GetType().GetField("Width").GetValue(size));
            int height = Convert.ToInt32(size.GetType().GetField("Height").GetValue(size));
            var padding = (Padding)ButtonPaddingField.GetValue(panel);
            bool lockout = LockoutField != null && (bool)LockoutField.GetValue(panel);
            int startColumn = SetupPageColumn(panel, height, padding);

            for (int i = 0; i < Buttons.Count; i++)
            {
                var button = Buttons[i];

                if (i >= shown)
                {
                    button.Visible = false;
                    continue;
                }

                var atis = onAir[i];
                var control = GetATIS(atis.Index);
                int column = startColumn + Cells[i].X;
                int row = Cells[i].Y;

                button.Tag = atis.Index;
                var cell = new Rectangle(
                    padding.Left + column * (width + padding.Horizontal),
                    padding.Top + row * (height + padding.Vertical),
                    width, height);
                cell.Inflate(VSCSButton.Overhang, VSCSButton.Overhang);
                button.Bounds = cell;
                button.Set($"{control?.ICAO} {control?.ID}".Trim(), "Monitor", Monitored == atis.Index, lockout);
                button.Visible = true;
                button.BringToFront();
            }
        }

        // The Setup page's first column, as vatSys lays the VSCS out: the frequency buttons fill columns from the
        // left, top to bottom, then come the menu column (Setup, Coord, Text, Group) and then the page.
        private static int SetupPageColumn(Control panel, int height, Padding padding)
        {
            int column = 0;
            int row = 0;
            int count = Audio.VSCSFrequencies.Count;

            for (int i = 0; i < count; i++)
            {
                int bottom = padding.Top + row * (height + padding.Vertical) + height;

                if (bottom > panel.ClientRectangle.Bottom)
                {
                    column++;
                    row = 0;
                }

                row++;
            }

            return column + 2;
        }

        private void RemoveButtons()
        {
            foreach (var button in Buttons)
            {
                try
                {
                    button.Parent?.Controls.Remove(button);
                    button.Dispose();
                }
                catch { }
            }

            Buttons.Clear();
            Panel = null;
        }

        public void Dispose()
        {
            Timer.Stop();
            Timer.Dispose();

            try
            {
                StopMonitoring();
            }
            catch { }

            RemoveButtons();
        }
    }
}
