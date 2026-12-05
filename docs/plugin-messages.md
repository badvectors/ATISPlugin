# Messages from other plugins

Other vatSys plugins can send messages to the ATIS Editor with [vatSysToolbox](https://github.com/YuKitsune/vatSysToolbox)'s `IPluginMessenger`. Messages stay in memory, inside vatSys.

| Message | State |
|---|---|
| [Open the editor](#open-the-editor) | Available |
| [Restore ATISs](#restore-atiss-proposed) | Proposed, to agree with the ozserver plugin |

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

This message isn't built yet. It's proposed for handover and crash recovery, and is to be agreed with the ozserver plugin.

`com.badvectors.atisplugin.restore` is a request (`RequestAsync`). The reply comes once the controller has answered the confirmation.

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
    public string Status { get; set; } = "";     // "restored", "declined" or "failed"
    public string? Reason { get; set; }          // Set when Status is "failed" or "declined"
    public string? Letter { get; set; }          // Set when Status is "restored"
}
```

What the ATIS Editor does:

1. **Checks the whole request first.** It fails every ICAO, without asking the controller, for these reasons:
   - `not-connected`: vatSys isn't connected to the network.
   - `not-live-network`: vatSys is connected to Sweatbox, a LAN or a local server. Saved ATISs are only for the live network.
   - `not-valid-atc`: the connection can't hold an ATIS.
   - `busy`: another restore is waiting for the controller.
2. **Gets each airport's saved ATIS from ozserver.** Then it checks each airport, and fails it for one of these reasons:
   - `unknown-airport`: the airport isn't in the dataset's ATIS.xml.
   - `already-online`: the airport's `_ATIS` is already connected.
   - `no-free-slot`: all four ATIS slots are in use.
   - `single-atis-only`: a DEL, GND or TWR position may hold only one ATIS.
   - `no-saved-atis`: ozserver has no saved ATIS for the airport, or didn't answer in time.
   - `too-old`: the saved ATIS is more than 3 hours old.
   - `unusable`: the saved ATIS has no letter or no text, or it's a Zulu ATIS.
3. **Asks the controller once, for all the airports that passed.** One window lists each airport with its ATIS letter and age, for example "YSSY  K  12 min", with one "Restore" and one "Cancel".
   - "Cancel" makes those airports `declined`.
   - No answer within 2 minutes also makes them `declined`, with the reason `timeout`.
   - If no airport passed, the ATIS Editor shows no window and replies immediately.
4. **Restores each airport when the controller clicks "Restore".** It connects the airport's `_ATIS` and publishes the saved ATIS unchanged: the same letter, text and changed (+) marks. The audio is text-to-speech. After that, the usual METAR suggestions apply.
   - If the connection fails, the airport fails with the reason `connect-failed`.
5. **Shows no errors to the controller.** Each failure goes back in the reply.

Notes for the sender:

- The messenger has no timeout of its own. Give `RequestAsync` a cancellation token that allows for the 2-minute confirmation and a few seconds to get the saved ATISs.
- The ATIS Editor doesn't retry, wait for a connection or queue requests. If a restore fails, the reply says why, and the sender decides whether to ask again.

## Ideas for later

These aren't agreed.

- `com.badvectors.atisplugin.atis-changed`: a broadcast when an ATIS goes live, changes letter or is deleted. Payload: `{ Icao, Letter, State ("live" or "deleted"), UpdatedUtc }`. Other plugins would then know which ATISs this vatSys holds.
- `com.badvectors.atisplugin.get-atises`: a request whose reply lists the ATISs held now, in the same shape.
