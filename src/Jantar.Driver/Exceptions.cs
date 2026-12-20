namespace Jantar.Driver;

/// <summary>Base class of every error the driver throws for port or controller trouble.</summary>
public class JantarException : Exception
{
    public JantarException(string message) : base(message) { }
    public JantarException(string message, Exception? innerException) : base(message, innerException) { }
}

/// <summary>The serial port cannot be opened, written or read (for example, the adapter is gone).</summary>
public sealed class JantarPortException : JantarException
{
    public JantarPortException(string message) : base(message) { }
    public JantarPortException(string message, Exception? innerException) : base(message, innerException) { }
}

/// <summary>No complete reply arrived within the reply timeout.</summary>
public sealed class JantarTimeoutException : JantarException
{
    public JantarTimeoutException(string message) : base(message) { }
}

/// <summary>The reply was invalid: wrong hdr, addr, chk or len, or unexpected data.</summary>
public sealed class JantarProtocolException : JantarException
{
    public JantarProtocolException(string message) : base(message) { }
}
