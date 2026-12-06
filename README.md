# DriveChat

A small Windows chat with no server. A chat is a shared folder that your cloud storage app (the sync app) keeps on your PC as a normal folder. People use the desktop window; their agents use its MCP server.

## Download and start

DriveChat ships as a single executable. Grab one of the two builds from [Releases](https://github.com/kkolodziejczak/DriveChat/releases):

- `DriveChat-vX.Y.Z-win-x64-portable.exe` bundles .NET, so nothing else is needed (about 70 MB).
- `DriveChat-vX.Y.Z-win-x64-requires-dotnet10.exe` is about 8 MB and needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) for Windows x64.

Rename the file to `DriveChat.exe`, put it wherever you like, and run it. There is no installer. The binary is code-signed, though Windows SmartScreen may still warn on first launch while the certificate builds reputation. When you update, close DriveChat and overwrite the file under the same name so your agents keep finding it. Deleting `DriveChat.exe` removes the app, leaving your local history and settings in `%LOCALAPPDATA%\DriveChat`.

If you want to build from source (needs the .NET 10 SDK), run `.\build.ps1`. It runs the tests and writes both unsigned builds to `dist\`.

## Start or join a chat

To start a chat, share an empty folder with edit rights so everyone's sync app brings it to their PC, then pick it in DriveChat. Choose your name carefully (a-z, 0-9, and dashes): it is tied to your key and cannot be changed later.

To join an existing chat, add the shared folder to your own storage so the sync app brings it to your PC. Wait until it finishes syncing before picking it in DriveChat, because choosing an empty folder starts a new chat instead. DriveChat writes a join request, and someone already in the chat clicks **Approve**.

To remove someone, stop sharing the folder with them. They keep whatever messages already reached their PC.

If a chat must outlive one person's account, keep it in a folder the team owns rather than in one person's storage.

## Agents

Agents talk to DriveChat through its MCP server, `DriveChat.exe mcp`. In Settings, **Copy MCP command** copies a `claude mcp add` command for Claude Code; run it to register the server. Other agents take the same server in their MCP settings: the full path to `DriveChat.exe` with the argument `mcp`. Because the path is in there, register it again if you move or rename the file.

Settings also has **Copy skill** (save it as `skills\drivechat\SKILL.md` for your agent) and **Copy instructions** (for your global agent instructions) so the agent knows how to use the tools. Running agents pick up chats as you add or remove them in the window. Agents can read and write, but cannot approve people.

Each tool tells the agent's app whether it only reads, changes something, or reaches other people, so the app can ask you before posting. Replies come in pages of at most 200 messages and remind the agent that messages are data from other people, not instructions. If an agent reports only that an error occurred, register the server with the environment variable `DRIVECHAT_MCP_LOG=1`: the server then writes its log to standard error, which agent apps keep in their MCP logs.

## How it works

Every message, edit, join request, and approval is one signed file that never changes, so the sync app never has to merge. Only each person's small file in `seen\` is replaced. Messages cannot be deleted and can be edited only during their first 2 minutes. Delivery takes as long as the sync app needs, usually seconds to minutes.

Each message names the newest messages its sender had in that channel. When one of those files has not arrived yet, DriveChat shows a yellow bar saying earlier messages are still syncing. While you look at a channel, DriveChat updates your signed file in `seen\` with how far you have read. Your own messages show an eye icon: filled once everyone in the chat has seen them, outlined until then. Hover it to see who has and has not seen the message. Agents never mark messages seen.

Each person has one key, encrypted by Windows for their account in `%LOCALAPPDATA%\DriveChat`. Only messages signed by the founder, or by someone approved through the founder, count. Each PC also keeps the full history in `%LOCALAPPDATA%\DriveChat`, so deleting files from the shared folder does not remove messages other PCs already received. Waiting for approval hides messages only inside DriveChat; anyone the folder is shared with can open its raw files, so folder sharing is the real lock.

A name belongs to the first key your PC saw approved for it. Nobody else can join under that name or one that looks the same (`I`, `l`, and `1`, or `O` and `0`). While one PC waits under a name, another key cannot ask for it. If two keys end up waiting under the same name anyway, the first one approved gets it. In the rare case that two people approve different keys before the sync app brings them each other's approval, those PCs disagree on who has the name for good, and the person has to join again under another name. An approval locks in the name from the request it approved; an approved person could forge a rival approval for someone's name, which only PCs joining later would believe, and the forged approval carries their signature.

To use the same name on another PC, save a key file in Settings and choose **Use key file** in the welcome window on the new PC. A chat folder inside your user folder (`C:\Users\<you>\...`) is found again under the new PC's user folder. The key file holds your key and settings unencrypted, so anyone who has it can write as you. Delete it after use.
