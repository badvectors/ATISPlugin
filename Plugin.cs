using Newtonsoft.Json;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.IO;
using System.Linq;
using System.Media;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;
using System.Windows.Forms;
using System.Xml.Serialization;
using vatsys;
using vatsys.Plugin;
using Timer = System.Timers.Timer;

namespace ATISPlugin
{
    [Export(typeof(IPlugin))]
    public class Plugin : IPlugin, IDisposable
    {
        public string Name => "ATIS Editor";
        public static string DisplayName => "ATIS Editor";

        private static readonly string RepositoryUrl = "https://raw.githubusercontent.com/badvectors/ATISPlugin/master";

        // Config files live in the profile's Plugins\Configs folder, prefixed ATIS there (e.g. ATISZulu.json) to
        // tell them apart from other plugins' configs. The repository copies, under these names, are only a
        // fallback for profiles that don't have them yet.
        private const string ZuluFile = "Zulu.json";
        private const string CodesFile = "Codes.json";
        private const string PresetsFile = "ATISPresets.xml";
        private const string OFCWFile = "OFCW.json";

        private static readonly HttpClient Client = new HttpClient();

        private static CustomToolStripMenuItem ATISMenu;

        public static ATISControl ATIS1;
        public static ATISControl ATIS2;
        public static ATISControl ATIS3;
        public static ATISControl ATIS4;

        private static EditorWindow Editor;

        public static readonly string ManualVoiceName = "Manual Recording";
        public static string DatasetPath => VatSysDatasetPath;
        public static string ConfigsPath => DatasetPath == null ? null : Path.Combine(DatasetPath, "Plugins", "Configs");

        private static string vatSysDatasetPath;
        private static bool vatSysDatasetPathChecked;

        private static string VatSysDatasetPath
        {
            get
            {
                if (vatSysDatasetPathChecked) return vatSysDatasetPath;

                vatSysDatasetPathChecked = true;

                try
                {
                    var settingsType = typeof(vatsys.ATIS).Assembly.GetType("vatsys.Properties.Settings");
                    var settings = settingsType?.GetProperty("Default")?.GetValue(null);
                    var path = settings == null ? null : settingsType.GetProperty("DatasetPath")?.GetValue(settings) as string;

                    if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path)) vatSysDatasetPath = path;
                }
                catch { }

                return vatSysDatasetPath;
            }
        }
        // Connected to the live VATSIM network, not Sweatbox, a local server or a LAN.
        public static bool OnLiveNetwork => Network.IsConnected && Network.IsOfficialServer;

        // Tower and below may only operate a single ATIS.
        public static bool SingleATISOnly
        {
            get
            {
                if (!Network.IsConnected) return false;

                var callsign = Network.Callsign;

                if (string.IsNullOrWhiteSpace(callsign)) return false;

                return callsign.EndsWith("_DEL") || callsign.EndsWith("_GND") || callsign.EndsWith("_TWR");
            }
        }

        public static ATIS ATISData { get; set; }
        public static ATISPresets Presets { get; set; } = new ATISPresets();
        public static List<ZuluInfo> ZuluInfo { get; set; } = new List<ZuluInfo>();
        public static List<OFCWInfo> OFCWInfo { get; set; } = new List<OFCWInfo>();
        public static List<CodeBlock> CodeBlocks { get; set; } = new List<CodeBlock>();

        public static SoundPlayer SoundPlayer { get; set; } = new SoundPlayer();
        private static Timer BroadcastTimer { get; set; } = new Timer();
        private static Timer TimedUpdatesTimer { get; set; } = new Timer();
        // Checks often enough for a METAR source's interval (e.g. 150 seconds) to be kept, not rounded up to minutes.
        private static Timer MetarSourceTimer { get; set; } = new Timer();
        // Runs only while a Zulu ATIS contact that has changed is given time to settle.
        private static Timer ZuluContactTimer { get; set; } = new Timer();
        public static ConcurrentQueue<ATISAudio> ToBroadcast { get; } = new ConcurrentQueue<ATISAudio>();

        // vatSys encodes bot audio with a single shared Opus encoder that is not
        // thread safe, so only one upload may run at a time. Overlapping uploads
        // corrupt the encoder until vatSys is restarted.
        private static readonly SemaphoreSlim BroadcastLock = new SemaphoreSlim(1, 1);

        public static List<VSCSFrequency> Frequencies { get; set; } = new List<VSCSFrequency>();

        // The VSCS's Monitor buttons, one per ATIS on air.
        private static ATISMonitor Monitor;

        public Plugin()
        {
            // Stay inactive on profiles without an ATIS.xml in their dataset.
            if (DatasetPath == null || !File.Exists(Path.Combine(DatasetPath, "ATIS.xml"))) return;

            vatsys.ATIS.Disable();

            try
            {
                Network.Connected += OnUpdate;
                Network.Disconnected += Network_Disconnected;

                Audio.VSCSFrequenciesChanged += Audio_VSCSFrequenciesChanged;
                Audio.FrequencyErrorStateChanged += Audio_VSCSFrequenciesChanged;
                Network.PrimaryFrequencyChanged += Audio_VSCSFrequenciesChanged;

                ATISMenu = new CustomToolStripMenuItem(CustomToolStripMenuItemWindowType.Main, CustomToolStripMenuItemCategory.Windows, new ToolStripMenuItem(DisplayName));
                ATISMenu.Item.Click += ATISMenu_Click;
                MMI.AddCustomMenuItem(ATISMenu);

                GetData();

                if (ATISData == null)
                {
                    Errors.Add(new Exception("Could not load ATIS data."), DisplayName);
                    return;
                }

                ATIS1 = new ATISControl(1);
                ATIS2 = new ATISControl(2);
                ATIS3 = new ATISControl(3);
                ATIS4 = new ATISControl(4);

                ATIS1.StatusChanged += OnUpdate;
                ATIS2.StatusChanged += OnUpdate;
                ATIS3.StatusChanged += OnUpdate;
                ATIS4.StatusChanged += OnUpdate;

                LinkedATIS.Held = () => AllATIS.ToList();

                // The division's METAR source, if its presets set one, on the live network only. Otherwise (no
                // source, Sweatbox, a private server) METARs come from vatSys alone.
                MetarSource.SourceFor = icao => OnLiveNetwork ? Presets?.GetMetarSource(icao) : null;

                MetarSource.Received = metar =>
                {
                    try
                    {
                        GuiThread.Run(() => { UpdateMetar(metar); });
                    }
                    catch
                    {
                        // Applied at the next request, or vatSys's METAR is used.
                    }
                };

                // Checked again as soon as another airport's ATIS is read or changes.
                LinkedATIS.Changed = () =>
                {
                    try
                    {
                        GuiThread.Run(() => { CheckTimedUpdates(); });
                    }
                    catch
                    {
                        // Checked at the next minute instead.
                    }
                };

                BroadcastTimer.Elapsed += new ElapsedEventHandler(BroadcastTimer_Elasped);
                BroadcastTimer.Interval = TimeSpan.FromSeconds(5).TotalMilliseconds;
                BroadcastTimer.AutoReset = false;
                BroadcastTimer.Start();

                TimedUpdatesTimer.Elapsed += new ElapsedEventHandler(TimedUpdatesTimer_Elapsed);
                TimedUpdatesTimer.Interval = UntilNextMinute();
                TimedUpdatesTimer.AutoReset = false;
                TimedUpdatesTimer.Start();

                MetarSourceTimer.Elapsed += new ElapsedEventHandler(MetarSourceTimer_Elapsed);
                MetarSourceTimer.Interval = TimeSpan.FromSeconds(15).TotalMilliseconds;
                MetarSourceTimer.AutoReset = true;
                MetarSourceTimer.Start();

                ZuluContactTimer.Elapsed += Network_OnlineATCChanged;
                ZuluContactTimer.Interval = TimeSpan.FromSeconds(2).TotalMilliseconds;
                ZuluContactTimer.AutoReset = false;

                // Only once the ATIS exist to take the METARs.
                MET.Instance.ProductsChanged += METARChanged;

                // On the GUI thread, which owns the VSCS.
                GuiThread.Run(() =>
                {
                    Monitor = new ATISMonitor(index => AllATIS.FirstOrDefault(x => x.Number == index + 1));
                    Monitor.Start();
                });

                Network.OnlineATCChanged += Network_OnlineATCChanged;

                // Messages from other plugins, once there's an editor and ATIS for them. Silent if it can't start.
                try { PluginMessages.Start(); } catch { }
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception(ex.Message), DisplayName);
                if (ex.InnerException != null) Errors.Add(new Exception(ex.InnerException.Message), DisplayName);
            }

            _ = GetZuluInfo();

            _ = GetOFCWInfo();

            _ = GetCodeBlocks();

            _ = GetPresets();
        }

        // The other airports an airport's ATIS depends on, by its presets (e.g. YPPH for YPJT).
        public static List<string> LinkedAirports(string icao)
        {
            var airport = icao == null ? null : Presets?.GetAirport(icao);

            if (airport == null) return new List<string>();

            return airport.AutoAdds.Where(x => x.IsLinked).Select(x => x.Airport)
                .Concat(airport.Modes.Where(x => x.IsLinked).Select(x => x.Airport))
                .ToList();
        }

        private static IEnumerable<ATISControl> AllATIS => new[] { ATIS1, ATIS2, ATIS3, ATIS4 }.Where(x => x != null);

        // Handled on the GUI thread, like the timed updates, as it changes the suggestions and can open the editor.
        private void METARChanged(object sender, MET.ProductsChangedEventArgs e)
        {
            try
            {
                GuiThread.Run(() => { UpdateMetar(e); });
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception($"Could not update ATIS from METAR: {ex.Message}"), DisplayName);
            }
        }

        private void UpdateMetar(MET.ProductsChangedEventArgs e)
        {
            try
            {
                var products = MET.Instance.GetProducts(e.ProductRequest);

                if (products == null || products.Count == 0) return;

                var metar = products[0];

                if (metar.Type != MET.ProductType.VATSIM_METAR || metar.Text == "No product available.") return;

                var atis = GetATIS(metar.Icao);

                if (atis == null) return;

                var updated = atis.UpdateMetar(metar.Text);

                OnMETARUpdate(atis.Number, updated);
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception($"Could not update ATIS from METAR: {ex.Message}"), DisplayName);
            }
        }

        // A report from the division's METAR source, used if it's newer than the ATIS's METAR.
        private void UpdateMetar(SourceMetar metar)
        {
            try
            {
                if (!MetarSource.IsUsed(metar.ICAO)) return;

                var atis = GetATIS(metar.ICAO);

                if (atis == null) return;

                var updated = atis.UpdateMetar(metar.Text, metar.Source);

                OnMETARUpdate(atis.Number, updated);
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception($"Could not update ATIS from METAR: {ex.Message}"), DisplayName);
            }
        }

        private ATISControl GetATIS(string icao) => AllATIS.FirstOrDefault(x => x.ICAO == icao);

        // Reads a config file from the profile. If the profile doesn't have it, it's downloaded from the
        // repository and saved there. A file already in the profile is always used as is.
        private static async Task<string> GetConfigFile(string fileName)
        {
            var profileFileName = fileName.StartsWith("ATIS") ? fileName : "ATIS" + fileName;

            var path = ConfigsPath == null ? null : Path.Combine(ConfigsPath, profileFileName);

            if (path != null && File.Exists(path)) return File.ReadAllText(path);

            var content = await Client.GetStringAsync($"{RepositoryUrl}/{fileName}");

            try
            {
                // Only save into a profile that exists, rather than creating one.
                if (path != null && Directory.Exists(DatasetPath))
                {
                    Directory.CreateDirectory(ConfigsPath);

                    File.WriteAllText(path, content);
                }
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception($"Could not save {profileFileName} to the profile: {ex.Message}"), DisplayName);
            }

            return content;
        }

        private static async Task GetPresets()
        {
            try
            {
                var content = await GetConfigFile(PresetsFile);

                var serializer = new XmlSerializer(typeof(ATISPresets));

                using (var reader = new StringReader(content))
                {
                    Presets = (ATISPresets)serializer.Deserialize(reader) ?? new ATISPresets();
                }
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception($"Could not load ATIS presets: {ex.InnerException?.Message ?? ex.Message}"), DisplayName);
            }
        }

        private static async Task GetCodeBlocks()
        {
            try
            {
                var response = await GetConfigFile(CodesFile);

                var codeBlocks = JsonConvert.DeserializeObject<CodeBlock[]>(response);

                foreach (var codeBlock in codeBlocks)
                {
                    CodeBlocks.Add(codeBlock);
                }
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception(ex.Message), DisplayName);
            }
        }


        private static async Task GetZuluInfo()
        {
            try
            {
                var response = await GetConfigFile(ZuluFile);

                var zuluInfo = JsonConvert.DeserializeObject<ZuluInfo[]>(response);

                foreach (var info in zuluInfo)
                {
                    ZuluInfo.Add(info);
                }
            }
            catch (Exception ex) 
            {
                Errors.Add(new Exception(ex.Message), DisplayName);
            }
        }

        private static async Task GetOFCWInfo()
        {
            try
            {
                var response = await GetConfigFile(OFCWFile);

                var ofcwInfo = JsonConvert.DeserializeObject<OFCWInfo[]>(response);

                foreach (var info in ofcwInfo)
                {
                    OFCWInfo.Add(info);
                }
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception(ex.Message), DisplayName);
            }
        }

        // Dispatch queued audio without waiting for the next poll, so the
        // broadcast starts close to the time the timecheck was spoken for.
        public static void BroadcastNow()
        {
            BroadcastTimer.Stop();
            BroadcastTimer.Interval = 250;
            BroadcastTimer.Start();
        }

        // An exception escaping an async void handler would take vatSys down, so it catches everything.
        private async void BroadcastTimer_Elasped(object sender, ElapsedEventArgs e)
        {
            try
            {
                // BroadcastNow can fire this handler while an earlier one is still
                // uploading, so wait for it to finish rather than running alongside it.
                await BroadcastLock.WaitAsync();

                try
                {
                    while (ToBroadcast.TryDequeue(out var atb))
                    {
                        if (!OnLiveNetwork) continue;

                        if (!Network.GetATISConnected(atb.ATISIndex)) continue;

                        try
                        {
                            await StartVoiceATIS(atb);
                        }
                        catch (Exception ex)
                        {
                            Errors.Add(new Exception($"Could not start voice ATIS: {ex.Message}"), DisplayName);
                        }
                    }
                }
                finally
                {
                    BroadcastLock.Release();
                }
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception($"Could not broadcast ATIS: {ex.Message}"), DisplayName);
            }
            finally
            {
                if (!Disposed)
                {
                    // Audio queued while this handler was finishing must not wait for the slow poll.
                    BroadcastTimer.Interval = ToBroadcast.IsEmpty ? TimeSpan.FromSeconds(5).TotalMilliseconds : 250;

                    BroadcastTimer.Start();
                }
            }
        }

        // SFC COND clearing, windshear expiry and OPR INFO FM times are time based, so check them at the start of
        // every minute (an FM time alerts as that minute begins). The timer runs on a background thread, so the
        // check is done on the GUI thread, which owns the editor and the suggestions.
        private void TimedUpdatesTimer_Elapsed(object sender, ElapsedEventArgs e)
        {
            try
            {
                GuiThread.Run(() => { CheckTimedUpdates(); });
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception($"Could not check ATIS timed updates: {ex.Message}"), DisplayName);
            }
            finally
            {
                if (!Disposed)
                {
                    TimedUpdatesTimer.Interval = UntilNextMinute();
                    TimedUpdatesTimer.Start();
                }
            }
        }

        // Each airport held is asked for once its source's interval is up; nothing is sent without a source.
        private void MetarSourceTimer_Elapsed(object sender, ElapsedEventArgs e)
        {
            try
            {
                if (Disposed || !OnLiveNetwork) return;

                _ = MetarSource.Refresh(AllATIS.Select(x => new { x.ICAO, x.IsZulu }).Where(x => x.ICAO != null && !x.IsZulu).Select(x => x.ICAO).ToList());
            }
            catch
            {
                // Asked at the next check.
            }
        }

        // Just past the next minute, as a timer can fire a little early.
        private static double UntilNextMinute()
        {
            var now = DateTime.UtcNow;

            var next = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, DateTimeKind.Utc).AddMinutes(1);

            return (next - now).TotalMilliseconds + 250;
        }

        private void CheckTimedUpdates()
        {
            try
            {
                // Read again for the next check.
                _ = LinkedATIS.Refresh(AllATIS.Where(x => x.ICAO != null && !x.IsZulu).SelectMany(x => LinkedAirports(x.ICAO)).ToList());

                foreach (var atis in AllATIS)
                {
                    if (atis.CheckTimedUpdates(DateTime.UtcNow)) OnMETARUpdate(atis.Number, true);
                }
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception($"Could not check ATIS timed updates: {ex.Message}"), DisplayName);
            }

            CheckZuluContacts();
        }

        // Raised off the GUI thread as controllers log on and off, and with each of their position updates. The
        // minute timer and the timer for a contact that's settling check as well.
        private void Network_OnlineATCChanged(object sender, EventArgs e)
        {
            try
            {
                GuiThread.Run(() => { CheckZuluContacts(); });
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception($"Could not check the Zulu ATIS contact: {ex.Message}"), DisplayName);
            }
        }

        // Updates the contact on any Zulu ATIS whose best online station has changed, once it stays that way. Only
        // one that needs the controller opens the editor or plays the sound.
        private void CheckZuluContacts()
        {
            try
            {
                foreach (var atis in AllATIS)
                {
                    // Including the edits in a window that's been closed, which it still has when opened again.
                    var editor = Editor != null && !Editor.IsDisposed && Editor.Number == atis.Number ? Editor : null;

                    switch (atis.CheckZuluContact(DateTime.UtcNow, editor?.PendingZulu))
                    {
                        case ATISControl.ZuluCheck.Waiting:
                            if (!Disposed) ZuluContactTimer.Start();
                            break;
                        case ATISControl.ZuluCheck.Suggested:
                            OnMETARUpdate(atis.Number, true);
                            break;
                        // Neither is anything for the controller to act on: an open editor just shows the text.
                        case ATISControl.ZuluCheck.Saved:
                            editor?.SetPendingZulu(null);
                            OnMETARUpdate(atis.Number, false);
                            break;
                        case ATISControl.ZuluCheck.Unsaved:
                            editor?.SetPendingZulu(atis.ZuluUnsaved);
                            OnMETARUpdate(atis.Number, false);
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception($"Could not check the Zulu ATIS contact: {ex.Message}"), DisplayName);
            }
        }

        private static async Task StartVoiceATIS(ATISAudio atb)
        {
            try
            {
                await AFV.AddOrUpdateATISBot(atb.Audio, atb.ATISIndex, atb.Callsign, atb.Frequency, atb.VisPoint, atb.Duration);
            }
            catch (Exception ex) when (IsEncoderFault(ex) && ResetEncoder())
            {
                // A corrupted encoder fails every upload until vatSys is restarted,
                // so try again on the replacement.
                await AFV.AddOrUpdateATISBot(atb.Audio, atb.ATISIndex, atb.Callsign, atb.Frequency, atb.VisPoint, atb.Duration);
            }

            // On air, so the VSCS can monitor it.
            ATISMonitor.OnAir[atb.ATISIndex] = new OnAirATIS(atb.ATISIndex, atb.Callsign, atb.Frequency, atb.VisPoint);
        }

        // Network and validation errors are thrown elsewhere in vatSys, only a
        // corrupted encoder throws from inside the encoding itself.
        private static bool IsEncoderFault(Exception ex)
        {
            return !(ex is TimeoutException) && ex.StackTrace != null && ex.StackTrace.Contains("BotHelper2");
        }

        // Swap the shared Opus encoder in vatSys for a new one. Must only be
        // called while holding the BroadcastLock.
        private static bool ResetEncoder()
        {
            try
            {
                var helper = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(x => x.GetName().Name == "GeoVR.Connection.BotHelper2")?
                    .GetType("GeoVR.Connection.BotHelper2");

                var field = helper?.GetField("opusEncoder", BindingFlags.NonPublic | BindingFlags.Static);

                if (field == null || field.IsInitOnly) return false;

                var constructor = field.FieldType.GetConstructors().FirstOrDefault(x => x.GetParameters().Length == 3);

                if (constructor == null) return false;

                var application = Enum.Parse(constructor.GetParameters()[2].ParameterType, "OPUS_APPLICATION_VOIP");

                field.SetValue(null, constructor.Invoke(new object[] { 48000, 1, application }));

                return true;
            }
            catch
            {
                return false;
            }
        }

        // Raised off the GUI thread, but the editor reads Frequencies there, so it's rebuilt on the GUI thread.
        private void Audio_VSCSFrequenciesChanged(object sender, EventArgs e)
        {
            try
            {
                GuiThread.Run(() => { UpdateFrequencies(); });
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception($"Could not update the ATIS frequencies: {ex.Message}"), DisplayName);
            }
        }

        private void UpdateFrequencies()
        {
            try
            {
                Frequencies.Clear();

                var frequenciesUpdate = false;

                foreach (var frequency in Audio.VSCSFrequencies)
                {
                    if (!frequency.Transmit) continue;

                    frequenciesUpdate = true;

                    Frequencies.Add(frequency);
                }

                // Extending a frequency can bring a Zulu ATIS contact online.
                CheckZuluContacts();

                if (!IsEditorOpen()) return;

                if (Editor != null && !Editor.IsDisposed && frequenciesUpdate)
                {
                    Editor?.RefreshEvent.Invoke(this, null);
                }
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception($"Could not update the ATIS frequencies: {ex.Message}"), DisplayName);
            }
        }

        // Raised on vatSys's network thread, while the editor may be reading the ATIS lines on the GUI thread, so
        // they're reset there. An exception escaping the delegate would take vatSys down, so it's reported instead.
        private void Network_Disconnected(object sender, EventArgs e)
        {
            try
            {
                GuiThread.Run(async () =>
                {
                    try
                    {
                        await DeleteAll();
                    }
                    catch (Exception ex)
                    {
                        Errors.Add(new Exception($"Could not delete the ATIS: {ex.Message}"), DisplayName);
                    }
                });
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception($"Could not delete the ATIS: {ex.Message}"), DisplayName);
            }
        }

        // Each ATIS is deleted on its own, so one failing doesn't leave the others connected.
        private static async Task DeleteAll()
        {
            while (ToBroadcast.TryDequeue(out _)) { }

            foreach (var atis in AllATIS.ToList())
            {
                try
                {
                    await atis.Delete();
                }
                catch (Exception ex)
                {
                    Errors.Add(new Exception($"Could not delete ATIS {atis.Number}: {ex.Message}"), DisplayName);
                }
            }
        }

        // Raised by the network and by each ATIS, where an exception would take vatSys down, so it's reported instead.
        private void OnUpdate(object sender, EventArgs e)
        {
            try
            {
                if (!IsEditorOpen()) return;

                Editor?.RefreshEvent.Invoke(this, null);
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception($"Could not refresh the ATIS editor: {ex.Message}"), DisplayName);
            }
        }

        private static void PlayUpdateSound()
        {
            var sound = Path.Combine(Helpers.GetProgramFolder(), "wav", "AIS.wav");

            SoundPlayer.SoundLocation = sound;

            SoundPlayer.Play();
        }

        private void OnMETARUpdate(int number, bool updated)
        {
            if (!updated)
            {
                if (IsEditorOpen() && Editor.Number == number)
                {
                    Editor?.RefreshEvent.Invoke(null, new RefreshEventArgs(number));
                }

                return;
            }

            if (!IsEditorOpen())
            {
                ShowEditorWindow();

                Editor?.RefreshEvent.Invoke(null, new RefreshEventArgs(number));

                PlayUpdateSound();

                return;
            }
            else
            {
                Editor?.RefreshEvent.Invoke(null, null);

                if (Editor?.Number == number) return;

                PlayUpdateSound();
            }
        }

        private void GetData()
        {
            ATISData = (ATIS)LoadXML(DatasetPath + "\\ATIS.xml", typeof(ATIS));
        }

        public object LoadXML(string filePath, Type type)
        {
            if (!File.Exists(filePath)) return null;

            var fileContents = File.ReadAllText(filePath);

            var serializer = new XmlSerializer(type);

            using (StringReader reader = new StringReader(fileContents))
            {
                return serializer.Deserialize(reader);
            }
        }

        private void ATISMenu_Click(object sender, EventArgs e)
        {
            try
            {
                ShowEditorWindow();
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception($"Could not open the ATIS editor: {ex.Message}"), DisplayName);
            }
        }

        // Asked for by another plugin (on the GUI thread): opens the editor, at the airport's ATIS if one is held.
        // An airport this plugin doesn't hold just opens the editor as the menu item does.
        internal static void OpenEditor(string icao)
        {
            try
            {
                ShowEditorWindow();

                var atis = string.IsNullOrWhiteSpace(icao) ? null :
                    AllATIS.FirstOrDefault(x => string.Equals(x.ICAO, icao.Trim(), StringComparison.OrdinalIgnoreCase));

                // Queued after the window is shown (which is queued too), so the editor's first load, which starts
                // on ATIS 1, comes before the switch to this one.
                if (atis != null) GuiThread.Run(() => Editor?.RefreshEvent?.Invoke(null, new RefreshEventArgs(atis.Number)));
            }
            catch
            {
                // Another plugin's request: the controller can still open the editor from the menu.
            }
        }

        private static bool IsEditorOpen() => Editor != null && !Editor.IsDisposed && Editor.Visible;

        private static void ShowEditorWindow()
        {
            if (ATISData == null)
            {
                Errors.Add(new Exception("Plugin was not started due to missing data."), DisplayName);
                return;
            }

            if (Editor == null || Editor.IsDisposed)
            {
                Editor = new EditorWindow();
            }

            var mainForm = Application.OpenForms["MainForm"];

            if (mainForm == null) return;

            try
            {
                GuiThread.Run(() =>
                {
                    Editor.Show(mainForm);

                    // Connection state may have changed while the window was closed.
                    Editor.RefreshEvent?.Invoke(null, null);
                });
            }
            catch { }
        }

        public void OnFDRUpdate(FDP2.FDR updated)
        {
            return;
        }

        public void OnRadarTrackUpdate(RDP.RadarTrack updated)
        {
            return;
        }

        private static bool Disposed { get; set; }

        public void Dispose()
        {
            Disposed = true;

            try { PluginMessages.Stop(); } catch { }

            try
            {
                MET.Instance.ProductsChanged -= METARChanged;

                Network.OnlineATCChanged -= Network_OnlineATCChanged;

                BroadcastTimer.Stop();
                BroadcastTimer.Dispose();

                TimedUpdatesTimer.Stop();
                TimedUpdatesTimer.Dispose();

                ZuluContactTimer.Stop();
                ZuluContactTimer.Dispose();

                MetarSourceTimer.Stop();
                MetarSourceTimer.Dispose();
            }
            catch { }

            _ = DeleteAll();
        }
    }
}
