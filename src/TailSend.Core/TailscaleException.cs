namespace TailSend.Core;

public sealed class TailscaleException : Exception
{
    public TailscaleException(string message)
        : base(message)
    {
    }

    public TailscaleException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
