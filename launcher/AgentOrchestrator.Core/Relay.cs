namespace AgentOrchestrator;

// Reports on the reporting thread (Progress<T> would post to the UI); the caller's own Progress<T> moves it there.
internal sealed class Relay<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
