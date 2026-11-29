using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using vatSysToolbox;
using vatSysToolbox.Extensions;
using vatSysToolbox.Infrastructure;
using vatSysToolbox.Messaging;
using vatSysToolbox.Windows;

namespace ATISPlugin
{
    // Messages from the other plugins in vatSys (e.g. Eurocat Menus, ozserver), through vatSysToolbox's messenger.
    // The toolbox is merged into this DLL, so it can't clash with another plugin's copy, or with the older
    // System.Text.Json that vatSys loads. Whatever goes wrong with messaging stays silent: the plugin works the
    // same without it, and a fault here mustn't reach the controller or take vatSys down.
    internal static class PluginMessages
    {
        // Other plugins send to this mailbox, with message types prefixed by it.
        public const string Mailbox = "com.badvectors.atisplugin";

        // Opens the editor, at the given airport's ATIS if this plugin holds it. The payload is optional.
        public const string OpenEditor = Mailbox + ".open-atis-editor";

        // Payloads are JSON (the toolbox's default). Names are read whatever their case, so a sender's own
        // naming convention is still understood.
        private static readonly JsonMessageSerializer Json = new JsonMessageSerializer(new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        private static PluginMessenger Messenger;

        public static void Start()
        {
            try
            {
                // No error reporter: a message that can't be handled is dropped without a word.
                Messenger = new PluginMessenger(Mailbox, new InProcessTransport(), NullErrorReporter.Instance, NullLogger<PluginMessenger>.Instance);

                Messenger.Subscribe(OpenEditor, message =>
                {
                    var icao = Read<OpenEditorMessage>(message)?.Icao;

                    // Messages arrive on a background thread; the editor belongs to the GUI thread.
                    GuiThread.Run(() => Plugin.OpenEditor(icao));
                });

                Messenger.Start();
            }
            catch
            {
                // Another copy of this plugin already has the mailbox, or the toolbox couldn't load: no messages.
                Messenger = null;
            }
        }

        public static void Stop()
        {
            try
            {
                var messenger = Messenger;

                Messenger = null;

                // Not waited for: vatSys is closing, and the messenger stops within a few seconds on its own.
                if (messenger != null) _ = Task.Run(async () => { try { await messenger.DisposeAsync(); } catch { } });
            }
            catch { }
        }

        // The payload, or null when there's none or it can't be read (the message is then handled as if it had none).
        private static T Read<T>(PluginMessage message) where T : class
        {
            try
            {
                if (message?.Payload == null || message.Payload.Length == 0) return null;

                return message.Deserialize<T>(Json);
            }
            catch
            {
                return null;
            }
        }
    }

    public class OpenEditorMessage
    {
        // Optional: the airport whose ATIS to show, if this plugin holds it.
        public string Icao { get; set; }
    }
}
