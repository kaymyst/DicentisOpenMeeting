# DicentisOpenMeeting

A command-line tool to activate and open meetings on a Bosch DICENTIS Conference System via the Conference Protocol WebSocket API.

## Requirements

- .NET 8 runtime (or use the self-contained published exe)
- Network access to the DICENTIS server on port 31416
- A Conference Protocol user account with `canManageMeeting` permission

## Usage

```
DicentisOpenMeeting <server> <username> <password> [meeting-name]
```

| Argument | Description |
|---|---|
| `server` | DICENTIS server hostname or IP address |
| `username` | Conference Protocol username |
| `password` | Conference Protocol password |
| `meeting-name` | (optional) Meeting title to activate & open |

### List all meetings

```
DicentisOpenMeeting.exe 192.168.1.100 admin password123
```

Output:

```
Found 3 meeting(s):

  [deactivated] "Board Meeting" (id: a1b2c3...)
  [deactivated] "Weekly Standup" (id: d4e5f6...)
  [opened]      "Town Hall" (id: g7h8i9...)
```

### Open a meeting

```
DicentisOpenMeeting.exe 192.168.1.100 admin password123 "Board Meeting"
```

The meeting name is matched case-insensitively. Partial matches are supported — `board` would match `"Board Meeting"`.

## Behavior

1. Connects to `wss://<server>:31416/Dicentis/API` using the `DICENTIS_1_0` sub-protocol
2. Authenticates with the provided credentials
3. Retrieves the list of meetings via `GetMeetings`
4. If another meeting is currently active/opened, it closes and deactivates it first
5. Activates the target meeting (`ActivateMeeting`)
6. Opens it (`OpenMeeting`)

Self-signed certificates are accepted by default (DICENTIS ships with self-signed certs).

## Build

```
cd DicentisOpenMeeting
dotnet build
```

### Publish as single-file exe

```
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o ../publish
```

The output exe will be in the `publish/` folder.
