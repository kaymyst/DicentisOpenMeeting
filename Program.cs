using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

if (args.Length < 3)
{
    Console.WriteLine("Usage: DicentisOpenMeeting <server> <username> <password> [meeting-name]");
    Console.WriteLine();
    Console.WriteLine("  server        DICENTIS server hostname or IP");
    Console.WriteLine("  username      Conference Protocol username");
    Console.WriteLine("  password      Conference Protocol password");
    Console.WriteLine("  meeting-name  (optional) Meeting title to activate & open. If omitted, lists all meetings.");
    return 1;
}

var server = args[0];
var username = args[1];
var password = args[2];
var meetingName = args.Length >= 4 ? string.Join(" ", args.Skip(3)) : null;

using var client = new DicentisClient(server);

try
{
    Console.WriteLine($"Connecting to wss://{server}:31416/Dicentis/API ...");
    await client.ConnectAsync();
    Console.WriteLine("Connected.");

    Console.WriteLine("Logging in...");
    LoginResult loginResult = null!;
    for (int attempt = 1; attempt <= 3; attempt++)
    {
        loginResult = await client.LoginAsync(username, password);
        if (loginResult.LoggedIn)
            break;
        if (attempt < 3)
        {
            Console.WriteLine($"Login attempt {attempt} failed, retrying...");
            await Task.Delay(500);
        }
    }
    if (!loginResult.LoggedIn)
    {
        Console.Error.WriteLine("Login failed after 3 attempts. Check credentials.");
        return 1;
    }
    Console.WriteLine($"Logged in (userId: {loginResult.UserId})");

    Console.WriteLine("Fetching meetings...");
    var meetings = await client.GetMeetingsAsync();

    if (meetings.Count == 0)
    {
        Console.WriteLine("No meetings found on the server.");
        return 1;
    }

    if (meetingName == null)
    {
        Console.WriteLine($"\nFound {meetings.Count} meeting(s):\n");
        foreach (var m in meetings)
        {
            Console.WriteLine($"  [{m.State}] \"{m.Title}\" (id: {m.MeetingId})");
            if (!string.IsNullOrEmpty(m.Description))
                Console.WriteLine($"           {m.Description}");
        }
        Console.WriteLine("\nRe-run with a meeting name to activate & open it.");
        return 0;
    }

    // Find meeting by name (case-insensitive, exact then partial)
    var meeting = meetings.FirstOrDefault(m =>
        string.Equals(m.Title, meetingName, StringComparison.OrdinalIgnoreCase));

    meeting ??= meetings.FirstOrDefault(m =>
        m.Title != null && m.Title.Contains(meetingName, StringComparison.OrdinalIgnoreCase));

    if (meeting == null)
    {
        Console.Error.WriteLine($"No meeting found matching \"{meetingName}\".");
        Console.WriteLine("Available meetings:");
        foreach (var m in meetings)
            Console.WriteLine($"  [{m.State}] \"{m.Title}\"");
        return 1;
    }

    Console.WriteLine($"Found meeting: \"{meeting.Title}\" (state: {meeting.State})");

    if (meeting.State == "opened")
    {
        Console.WriteLine("Meeting is already opened.");
        return 0;
    }

    // Deactivate any currently active meeting first
    var activeMeeting = meetings.FirstOrDefault(m =>
        m.MeetingId != meeting.MeetingId && (m.State == "activated" || m.State == "opened"));

    if (activeMeeting != null)
    {
        Console.WriteLine($"Closing currently active meeting \"{activeMeeting.Title}\"...");
        if (activeMeeting.State == "opened")
            await client.SendOperationAsync("CloseMeeting");
        await client.SendOperationAsync("DeactivateMeeting");
        Console.WriteLine("Previous meeting deactivated.");
        await Task.Delay(500);
    }

    // Activate if needed
    if (meeting.State is "deactivated" or "closed")
    {
        Console.WriteLine($"Activating meeting \"{meeting.Title}\"...");
        await client.SendOperationAsync("ActivateMeeting", new { meetingId = meeting.MeetingId });
        Console.WriteLine("Meeting activated.");
        await Task.Delay(500);
    }

    // Open the meeting
    Console.WriteLine($"Opening meeting \"{meeting.Title}\"...");
    await client.SendOperationAsync("OpenMeeting");
    Console.WriteLine("Meeting opened successfully.");

    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}

// --- DICENTIS WebSocket Client ---

class DicentisClient : IDisposable
{
    private readonly ClientWebSocket _ws = new();
    private readonly string _server;
    private int _messageId;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public DicentisClient(string server)
    {
        _server = server;
        _ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        _ws.Options.AddSubProtocol("DICENTIS_1_0");
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        var uri = new Uri($"wss://{_server}:31416/Dicentis/API");
        await _ws.ConnectAsync(uri, ct);
    }

    public async Task<LoginResult> LoginAsync(string user, string password, CancellationToken ct = default)
    {
        var response = await SendAndReceiveAsync("Login", new { user, password }, ct);
        return JsonSerializer.Deserialize<LoginResult>(
            response.GetProperty("parameters").GetRawText(), JsonOptions)!;
    }

    public async Task<List<Meeting>> GetMeetingsAsync(CancellationToken ct = default)
    {
        var response = await SendAndReceiveAsync("GetMeetings", new { }, ct);
        var meetingsJson = response.GetProperty("parameters").GetProperty("meetings");
        return JsonSerializer.Deserialize<List<Meeting>>(meetingsJson.GetRawText(), JsonOptions) ?? [];
    }

    public async Task<JsonElement> SendOperationAsync(string operation, object? parameters = null, CancellationToken ct = default)
    {
        return await SendAndReceiveAsync(operation, parameters ?? new { }, ct);
    }

    private async Task<JsonElement> SendAndReceiveAsync(string operation, object parameters, CancellationToken ct)
    {
        var msgId = Interlocked.Increment(ref _messageId);
        var request = new { messageId = msgId, operation, parameters };

        var json = JsonSerializer.Serialize(request, JsonOptions);
        await _ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);

        // Read responses, skipping events (messageId == 0)
        while (true)
        {
            var responseJson = await ReceiveFullMessageAsync(ct);
            using var doc = JsonDocument.Parse(responseJson);
            var root = doc.RootElement;

            var respMsgId = root.GetProperty("messageId").GetInt32();
            if (respMsgId == 0)
                continue; // skip event

            if (root.TryGetProperty("operation", out var op) && op.GetString() == "error")
            {
                var errMsg = root.GetProperty("parameters").TryGetProperty("message", out var m)
                    ? m.GetString() : responseJson;
                throw new Exception($"Server error on '{operation}': {errMsg}");
            }

            if (respMsgId == msgId)
                return root.Clone();
        }
    }

    private async Task<string> ReceiveFullMessageAsync(CancellationToken ct)
    {
        var buffer = new byte[8192];
        var sb = new StringBuilder();
        WebSocketReceiveResult result;
        do
        {
            result = await _ws.ReceiveAsync(buffer, ct);
            sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
        } while (!result.EndOfMessage);
        return sb.ToString();
    }

    public void Dispose() => _ws.Dispose();
}

class LoginResult
{
    public bool LoggedIn { get; set; }
    public string? Token { get; set; }
    public string? UserId { get; set; }
}

class Meeting
{
    public string? MeetingId { get; set; }
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? State { get; set; }
    public string? MeetingStartDate { get; set; }
    public string? MeetingEndDate { get; set; }
    public string? IdentificationMethod { get; set; }
    public string? VerificationMethod { get; set; }
    public bool IsDefault { get; set; }
    public List<AgendaTopic>? AgendaList { get; set; }
}

class AgendaTopic
{
    public string? AgendaTopicId { get; set; }
    public string? Subject { get; set; }
    public string? Description { get; set; }
    public string? State { get; set; }
}
