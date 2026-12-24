# TaterCam Local API v1

List saved Looks and switch between them from a program running on the same PC. You can build a chat bot, a hotkey utility or a custom control panel. No Stream Deck hardware or plugin is required.

**Availability** · These examples require a preview build with **Settings → Stream Deck & API**. TaterCam 1.3.79 uses the older paired Stream Deck connection. See the [C# client](../Source/TaterClient.cs) for compatibility.

## Try it in PowerShell

1. Start TaterCam and save at least one Look.
2. Open **Settings → Stream Deck & API → Copy code**.
3. Open PowerShell in this folder. With the code still on the clipboard, run the following command. It sets the code for this terminal session without putting it in your command history.

```powershell
$env:TATERCAM_KEY = (Get-Clipboard -Raw).Trim()
```

Choose either example. Both use only standard libraries. Running without arguments lists your Looks and leaves the scene unchanged.

| Runtime | List Looks | Apply one Look |
| --- | --- | --- |
| Python 3.9+ | `python looks.py` | `python looks.py --apply "LOOK_ID"` |
| Node.js 20+ | `node looks.mjs` | `node looks.mjs --apply "LOOK_ID"` |

Replace `LOOK_ID` with an exact `id` from the list. **Applying a Look replaces the complete saved setup and can change a live broadcast.** Test off air first. If **Edit in preview** is active, changes stay private until you take them live. This API never starts the camera or an output.

Clear the session variable with `$env:TATERCAM_KEY = $null` when finished. The pairing code is shared with Stream Deck. Keep it out of source code, URLs, chat and logs. Generating a new code requires updating every paired client.

## Connect your own program

Use a native HTTP client with the base URL `http://127.0.0.1:5179/api/v1`. Send the pairing code in **`X-TaterCam-Key`** on every request. Disable proxies and redirects. Omit the `Origin` header entirely, including `Origin: null`. Browser pages cannot call this API directly.

The [OpenAPI 3.1 definition](openapi.json) describes both operations and their responses.

### `GET /looks`

Pairing alone is enough to list up to 100 saved Looks. The list can be empty. When no saved Look is active, `activeLookId` is `null`.

```json
{
  "ok": true,
  "connected": true,
  "looks": [{ "id": "look-one", "name": "Night Shift" }],
  "activeLookId": null
}
```

### `POST /looks/apply`

Requires current TaterCam access. Send `Content-Type: application/json` with exactly one field. Use a nonblank ID of up to 128 characters.

```json
{ "lookId": "look-one" }
```

HTTP 200 with `{"ok":true}` means TaterCam acknowledged the change. Allow 65 seconds for the client timeout. TaterCam waits up to 60 seconds for confirmation. Only one change can run at a time across all clients, including Stream Deck.

## Handle errors

Errors use `{"ok":false,"error":"busy"}` with an appropriate HTTP status. **Never replay a timed-out command.** If the connection drops or confirmation times out, check the active Look with a fresh GET before deciding what to do next.

| HTTP | What to do |
| --- | --- |
| 400 | Check the JSON. For `unknown_look`, refresh the list and update the mapping. |
| 401 / 429 | Stop requests and verify the code. Repeated failures lock pairing for 30 seconds to 15 minutes. |
| 403 | Omit `Origin` and check TaterCam access. |
| 404 / 405 | Check the build, path and HTTP method. |
| 409 | Drop the command. Another change is in progress. |
| 413 / 415 | Keep the body within 16 KiB and send JSON. |
| 422 | Check the Look in TaterCam before sending another command. |
| 503 | Wait for TaterCam to finish starting, then refresh the list. |
| 504 | Confirmation timed out. The change may have succeeded. |

For chat integrations, map approved commands such as `!night` to specific IDs. Ignore unknown commands, old messages and duplicates. Add a cooldown and drop requests while a change is running. Keep the pairing code inside your local program.
