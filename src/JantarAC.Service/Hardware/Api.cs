// Public surface of the hardware services used by the web layer.
// The bodies are implemented in the other files of this folder.
namespace JantarAC.Service.Hardware;

/// <summary>Hardware job priorities (spec section 2); a lower number runs first.</summary>
public static class Priority
{
    public const int Door = 1;
    public const int CheckInOut = 2;
    public const int Enroll = 3;
    public const int AntiPassback = 4;
    public const int Clock = 5;
    public const int Download = 6;
}

/// <summary>Live state of one controller kept by the worker (not stored in the database).</summary>
public sealed record ControllerLive(bool Online, string? LastReply, string? Clock, string? Model);

/// <summary>GET /api/doors and the `doors` WebSocket message.</summary>
public sealed record GateState(long ControllerId, bool Enabled, bool HeldOpen);
public sealed record ReaderState(long ReaderId, long ControllerId, bool Enabled, bool Disabled);
public sealed record DoorsDto(IReadOnlyList<GateState> Gates, IReadOnlyList<ReaderState> Readers);

/// <summary>Messages of the WebSocket (spec section 11); serialized with snake_case names.</summary>
public sealed record WsDoors(IReadOnlyList<GateState> Gates, IReadOnlyList<ReaderState> Readers) { public string Type => "doors"; }
public sealed record WsControllerItem(long Id, bool Enabled, bool Online, bool DownloadPending, string? LastReply);
public sealed record WsControllers(bool ComOk, IReadOnlyList<WsControllerItem> Controllers) { public string Type => "controllers"; }
public sealed record WsEvent(JantarAC.Service.Data.EventRow Event) { public string Type => "event"; }
public sealed record WsChanged(string Type) { public bool Changed => true; }
public sealed record WsDownload(long ControllerId, int Step, int Steps, int Percent, bool Done, string? Error) { public string Type => "download"; }
public sealed record WsEnroll(int? CardNumber, string? ExistingCode, string? Error) { public string Type => "enroll"; }
