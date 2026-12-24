# TaterCam Chat Looks

Let viewers switch your saved [TaterCam](https://tatercam.com/) Looks with YouTube chat commands like `!pilot`. This Windows companion also shows how to build your own TaterCam integration.

**TaterCam is required and distributed separately.** This repository contains only the Chat Looks companion and the [developer kit](examples/README.md).

**[Download Chat Looks 0.2.2 for Windows x64](https://github.com/AaronMacArthur/tatercam-chat-looks/releases/download/v0.2.2/TaterCam-Chat-Looks-0.2.2-win-x64.zip)** · [Release notes and checksum](https://github.com/AaronMacArthur/tatercam-chat-looks/releases/tag/v0.2.2)

This is an **unsigned test build**. Extract the ZIP and open `TaterCam Chat Looks.exe`. It includes .NET and requires the [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/). You need TaterCam running on the same PC and a public YouTube live chat. No YouTube sign-in or Stream Deck hardware is needed.

## Get started

1. Open TaterCam and save a Look for each outfit. Use the same scene and backdrop for each Look if you only want outfits to change.
2. In **Settings → Stream Deck & API**, click **Copy code**. In older versions choose **Stream Deck**. Keep this code private.
3. Open Chat Looks. Click **Paste code**, then **Connect TaterCam**.
4. Paste a YouTube live video link, click **Find chat**, then **Use this stream**. For automatic discovery, enter the channel @handle instead. If the channel has multiple live streams, pick one by title or video ID.
5. Each saved Look has its own command. Click **Enable** on the rows viewers can use, then **Start listening**.

![Sample command list](docs/chat-looks.png)

## Manage commands and channels

- A row showing `!pilot → Pilot` means a viewer can type `!pilot` to switch you to Pilot. Click **Copy commands** to share the enabled commands yourself.
- To rename a command, pause listening and click **Edit**. Enter a word such as `fly`. The app adds `!` and previews the result. Save the change. **Apply Look now** switches the full Look immediately.
- Click **Change chat** to select a different stream or channel. The app stops listening and keeps your command list. Click **Start listening** to resume.
- **Change** beside TaterCam lets you update its pairing code or disconnect. Sign in to a different TaterCam account inside TaterCam itself.
- The app remembers the verified channel, selected stream, pairing, commands and listening state. The window can stay minimized.

## During a stream

**LIVE** shows that YouTube is broadcasting. With Chat Looks open, a separate check reads the public broadcast status even when commands are off. **Listening for commands** means the app is reading chat. If it says **No commands enabled**, click **Enable** beside a Look, then **Start listening**.

Anyone in public chat can send **one command per message**, with no other text. Commands ignore case. `!pilot` and `!PILOT` are equivalent. Use 1–32 letters A–Z, numbers, dashes or underscores after the exclamation point.

New and renamed Looks start unchecked. Old chat, duplicate messages and commands received while another Look loads or during cooldown are dropped. The default cooldown is 10 seconds. Click the time to change it. **Pause** stops new commands and lets you edit your list. Closing Chat Looks also stops listening. The next launch restores your last listening preference, pairing, and command assignments.

If **Edit in preview** is active, changes stay private until you take them live. A protected edit or dialog in TaterCam can block changes. The companion never starts a camera or an output.

When you choose a specific video, Chat Looks stays on that video. If it ends, use **Change chat** to pick a new one. Check the video ID shown below the channel name against the `v=` part of the YouTube link. Only commands sent after listening starts can trigger a Look.

## If it’s quiet

- **Waiting for a live stream** means it will check again automatically. The channel must be publicly live with chat available to signed-out viewers.
- **Listening for commands · Top chat** means YouTube did not offer the full Live chat view. YouTube may filter messages. The companion uses the public chat window and can need an update if YouTube changes its layout.
- Check the Look is selected, wait out the cooldown and send a fresh command. If necessary, click **Refresh**. When TaterCam’s code changes, pair again.
- Use **Change → Disconnect** to remove the connection and assignments. Chat Looks saves settings with Windows user protection in `%LOCALAPPDATA%\TaterCam Chat Looks`. It keeps no chat log and posts nothing.

## Developer kit

- [Python](examples/looks.py) and [Node.js](examples/looks.mjs) show how to list and apply Looks. Start with the [pairing guide](examples/README.md) and [OpenAPI definition](examples/openapi.json). These examples require **Local API v1**, which is in preview.
- [TaterClient.cs](Source/TaterClient.cs) shows how Chat Looks also works with the older paired Stream Deck connection in TaterCam 1.3.79. It detects compatibility when reading the list and never retries a switch on another endpoint.
- [Chat.js](Source/Chat.js) reads the public chat window. [Commands.cs](Source/Commands.cs) handles chat commands. To support a different input, keep the TaterCam client and replace the chat reader.

Test off air first. Keep the pairing code in your local client, never in a chat message or a URL. Only accept commands you have explicitly mapped to saved Looks.

## Build and test

Use Windows x64 with the .NET 10 SDK and WebView2 Runtime. Run these PowerShell commands from the repository root. The offline test uses fixtures and does not need a live stream or TaterCam.

```powershell
dotnet run --project .\Source\ChatLooks.csproj -c Release -- --test
dotnet run --project .\Source\ChatLooks.csproj -c Release
```

To make a self-contained Windows build, run

```powershell
dotnet publish .\Source\ChatLooks.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
```

The downloadable ZIP includes third-party notices in `Licenses`.

## Contributing

Keep submissions limited to the companion, its documentation and examples. Never include TaterCam desktop source, application files, installers, update packages or pairing codes.
