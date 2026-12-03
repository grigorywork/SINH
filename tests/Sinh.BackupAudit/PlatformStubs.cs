namespace System.Windows
{
    internal class Application
    {
        public static Application Current => new Sinh.App.App();
        public AuditDispatcher Dispatcher { get; } = new();
    }

    internal sealed class AuditDispatcher
    {
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
    }
}

namespace Sinh.App
{
    internal sealed class App : System.Windows.Application
    {
        internal static string DataDirectory { get; set; } = "";
        internal void Notify(string title, string message, string kind) => throw new InvalidOperationException(message);
    }

    internal static class Localizer
    {
        internal static string Error(Exception error) => error.Message;
    }
}
