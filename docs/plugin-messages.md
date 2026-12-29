# Messages from other plugins

Other vatSys plugins can send messages to the ATIS Editor with [vatSysToolbox](https://github.com/YuKitsune/vatSysToolbox)'s `IPluginMessenger`. Messages stay in memory, inside vatSys.

| Message | State |
|---|---|
| [Open the editor](#open-the-editor) | Available |
| [Restore ATISs](#restore-atiss-proposed) | Proposed, to agree with the OzServer developers |

## Basics

- **Mailbox:** `com.badvectors.atisplugin`. Send messages to it by this name.
- **Message types** start with `com.badvectors.atisplugin.` and use kebab-case, as the toolbox recommends.
- **Payloads** are JSON, sent with the toolbox's `JsonMessageSerializer`. Each plugin keeps its own copy of the classes below, and the copies must match.
- **Casing:** the ATIS Editor reads property names in any case, so `icao` and `Icao` both work. Its replies use System.Text.Json's default PascalCase names (`Icao`, `Status`). A reader with default options is case-sensitive, so read replies with the same names, or set `PropertyNameCaseInsensitive`.
- **ICAO codes** are four letters, upper case.
- **Times** are UTC, in ISO 8601.
- **Failures are silent.** The ATIS Editor never shows a messaging error to the controller. A message it can't read is handled as if it had no payload, or dropped.

## Open the editor

`com.badvectors.atisplugin.open-atis-editor` is a direct message (`Send` or `SendAsync`), with no reply.

```csharp
public class OpenEditorMessage
{
    public string? Icao { get; set; }   // Optional: show this airport's ATIS, if the ATIS Editor holds it
}
```

- The payload is optional. With no payload, or an airport the ATIS Editor doesn't hold, it opens the editor as the menu item does.
- **Eurocat Menus** can send this message to the `com.badvectors.atisplugin` mailbox in place of its `AtisShim`.

## Restore ATISs (proposed)

This message isn't built yet. It's for crash recovery only, and is to be agreed with the OzServer developers. Handing an ATIS to another controller isn't covered.

After a vatSys crash or a dropped connection, the OzServer plugin sends the airports whose ATISs were on air. The ATIS Editor puts them back on air automatically, without asking the controller.

`com.badvectors.atisplugin.restore` is a request (`RequestAsync`). The reply comes once every airport has been restored or has failed.

```csharp
public class RestoreRequest
{
    public string[] Icaos { get; set; } = [];
}

public class RestoreReply
{
    public RestoreResult[] Results { get; set; } = [];   // One for each ICAO in the request, in the same order
}

public class RestoreResult
{
    public string Icao { get; set; } = "";
    public string Status { get; set; } = "";     // "restored" or "failed"
    public string? Reason { get; set; }          // Set when Status is "failed"
    public string? Letter { get; set; }          // Set when Status is "restored"
}
```

### What the OzServer plugin does

1. **Keeps a file on the PC of the ATISs on air.** It updates the file on every change, as a crash gives no chance to save. Recovery works on the same PC only, and the OzServer API doesn't change.
2. **Sends the request only after a crash or a dropped connection.** After a deliberate disconnect, it clears the file and sends nothing. `GracefulDisconnectReleaser` already tells the two apart.
3. **Sends it only if the controller reconnects on the same callsign.**
4. **Sends it once per connection,** after the session resume has settled.

The ATIS Editor clears all its ATISs when the network disconnects, which looks the same as the controller deleting them. The file must keep the ATISs cleared that way.

### What the ATIS Editor does

1. **Checks the whole request first.** It fails every ICAO for these reasons:
   - `not-connected`: vatSys isn't connected to the network.
   - `not-live-network`: vatSys is connected to Sweatbox, a LAN or a local server. Saved ATISs are only for the live network.
   - `not-valid-atc`: the connection can't hold an ATIS.
   - `busy`: another restore is still running.
2. **Gets each airport's saved ATIS from ozserver.** The request carries only ICAO codes, so the latest saved ATIS is used, even if another controller has run it since. Then it checks each airport, and fails it for one of these reasons:
   - `unknown-airport`: the airport isn't in the dataset's ATIS.xml.
   - `already-online`: the airport's `_ATIS` is already connected.
   - `no-free-slot`: all four ATIS slots are in use.
   - `single-atis-only`: a DEL, GND or TWR position may hold only one ATIS.
   - `no-saved-atis`: ozserver has no saved ATIS for the airport, or didn't answer in time.
   - `too-old`: the saved ATIS's letter was issued more than 3 hours ago.
   - `unusable`: the saved ATIS has no letter or no text, or it's a Zulu ATIS.
3. **Restores each airport that passed.** It connects the airport's `_ATIS` and publishes the saved ATIS unchanged: the same letter, text and changed (+) marks. The audio is text-to-speech, even for a controller who records their own. The Broadcast / Create New window isn't shown. After that, the usual METAR suggestions apply.
   - An airport is `restored` once its `_ATIS` has stayed connected for 10 seconds.
   - If the network refuses the connection, or it isn't up within 20 seconds, the airport fails with the reason `connect-failed`.
4. **Tries once.** The network can hold the old `_ATIS` for a while after a crash, and refuses a new one until it's gone. Neither plugin retries; the controller creates that ATIS by hand.
5. **Shows an error when an ATIS can't go on air,** as it does for one created by hand:
   - its `_ATIS` is already online (`already-online`)
   - the network refuses the connection, or it isn't up within 20 seconds (`connect-failed`)

   Every other failure goes back only in the reply.

### Timing

Airports are restored at the same time. The reply can take about 35 seconds: 5 to get the saved ATISs, 20 to connect and 10 to confirm. The messenger has no timeout of its own, so give `RequestAsync` a cancellation token of 60 seconds. This also covers a vatSys without the ATIS Editor, where no reply ever comes. A version of the ATIS Editor without this message fails the request with a `MessagingException`.

### To agree with the OzServer developers

- **An ATIS that drops first.** Each ATIS has its own connection. If one drops just before the controller's, the ATIS Editor deletes it while the controller still looks connected. We suggest the OzServer plugin treats a delete as deliberate only if the controller is still connected 30 seconds later.
- **How long a saved ATIS lasts.** ozserver deletes one 90 minutes after its last update by default (`NETWORK_ATIS_RETAIN_MINUTES`), so a longer absence can leave nothing to restore.

## Ideas for later

These aren't agreed.

- `com.badvectors.atisplugin.atis-changed`: a broadcast when an ATIS goes live, changes letter or is deleted. Payload: `{ Icao, Letter, State ("live" or "deleted"), UpdatedUtc }`. Other plugins would then know which ATISs this vatSys holds.
- `com.badvectors.atisplugin.get-atises`: a request whose reply lists the ATISs held now, in the same shape.
