using System;

namespace GitHub.Services.WebApi
{
    public sealed class MessageWebSocketUnavailableException : Exception
    {
        public MessageWebSocketUnavailableException()
            : base()
        { }

        public MessageWebSocketUnavailableException(string message)
            : base(message)
        { }

        public MessageWebSocketUnavailableException(string message, Exception innerException)
            : base(message, innerException)
        { }
    }
}
