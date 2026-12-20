namespace JantarAC.Service;

/// <summary>Who performs an action: a logged-in user, or the service itself (id and name null).</summary>
public sealed record Actor(long? Id, string? Name)
{
    public static readonly Actor Service = new(null, null);
}
