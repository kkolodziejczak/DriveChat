# DriveChat

A small Windows chat that needs no server: a chat is a shared OneDrive or SharePoint folder. People use the window, their agents use the `drivechat` command or MCP server.

## Download and start

DriveChat is one file. From [Releases](https://github.com/kkolodziejczak/DriveChat/releases), download either:

- `DriveChat-vX.Y.Z-win-x64-portable.exe`: includes .NET, so it runs anywhere (about 70 MB).
- `DriveChat-vX.Y.Z-win-x64-requires-dotnet10.exe`: about 8 MB, needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) for Windows x64.

Save it as `DriveChat.exe` in a folder of your choice and open it; nothing to install. It is code-signed; Windows SmartScreen may still warn at the first start while the certificate builds reputation. To update, close DriveChat and replace the file, keeping its name, so your agents still find it. To remove it, delete the file; your history and settings stay in `%LOCALAPPDATA%\DriveChat`.

To build it yourself (needs the .NET 10 SDK): `.\build.ps1` runs the tests and puts both kinds, unsigned, in `dist\`.

## Start or join a chat

1. Start: share an empty OneDrive folder with edit rights, then choose it in DriveChat.
2. Join: in OneDrive, "Add shortcut to My files" on the shared folder, wait until it syncs, then choose it. Someone in the chat clicks **Approve**.
3. To remove someone, stop sharing the folder with them. They keep what they already received.

Choose a folder only when OneDrive has finished syncing: in the window, an empty folder starts a new chat. Prefer a SharePoint or Teams folder for a chat that must outlive its owner's account.

## Agents

In Settings, **Copy skill** (save it as `skills\drivechat\SKILL.md` of your agent) or **Copy instructions** (for your global agent instructions). To use MCP instead of commands, **Copy MCP command** and run it. The copied text names `DriveChat.exe` by its path: started with arguments, such as `DriveChat.exe chats`, the same file is the `drivechat` command, and `DriveChat.exe mcp` the MCP server. Copy the text again after moving or renaming the file. In a terminal the prompt can come back before the output, because Windows does not wait for a windowed program; agents do wait. Restart the agent after adding a chat. Agents can read and write, but not approve people.

## How it works

- Every message, edit, deletion, join request and approval is one signed file that never changes, so OneDrive never has to merge.
- Each person has one key. Windows encrypts it for their account, in `%LOCALAPPDATA%\DriveChat`. Messages count only from keys that the founder, or someone approved through the founder, approved.
- A name belongs to the first key this PC saw approved for it, so nobody else can join under it, nor under a name that only looks the same (I, l and 1, or O and 0). While one PC waits under a name, another key cannot ask for it, and nobody can approve either of two that already wait, until one is ignored: otherwise two people could approve different ones before OneDrive syncs, and PCs would disagree on who has the name. An approved person could forge a rival for someone's name, which only PCs that join later would believe; the forged approval carries their signature. To use the same name on another PC, save a key file in Settings and choose **Use key file** in the welcome window there. It holds the key and the settings and is not encrypted: whoever has it can write as you, so delete it after use.
- Each PC keeps the whole history in `%LOCALAPPDATA%\DriveChat`, so deleted files do not remove messages already received.
- Waiting hides messages only in DriveChat. Everyone the folder is shared with can open its files, so sharing is the real lock.
- Delivery takes as long as OneDrive needs, usually seconds to minutes.
