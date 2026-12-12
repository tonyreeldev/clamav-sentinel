namespace ClamAVSentinel.Core.Engine;

/// <summary>Qué ejecutar. Los argumentos van como lista: nunca se arma una cadena de shell.</summary>
public sealed record ProcessRequest(string FileName, IReadOnlyList<string> Arguments)
{
    public string? WorkingDirectory { get; init; }

    /// <summary>Tiempo límite (solo en <see cref="IProcessRunner.RunAsync"/>); al vencer se mata el árbol.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>Cada línea de stdout (UTF-8 tolerante: bytes inválidos se reemplazan).</summary>
    public Action<string>? OnStdout { get; init; }

    /// <summary>Cada línea de stderr (UTF-8 tolerante).</summary>
    public Action<string>? OnStderr { get; init; }

    /// <summary>Se llama con el PID apenas arranca el proceso.</summary>
    public Action<int>? OnStarted { get; init; }
}

/// <summary>Resultado de una ejecución completa. Si se cortó, <see cref="ExitCode"/> es el del proceso matado.</summary>
public sealed record ProcessResult(int ExitCode, bool TimedOut, bool Cancelled)
{
    public bool Completed => !TimedOut && !Cancelled;
}

/// <summary>Proceso de larga duración (p. ej. clamd) arrancado sin esperar su fin.</summary>
public interface IRunningProcess : IDisposable
{
    int Id { get; }
    bool HasExited { get; }

    /// <summary>Código de salida, o null si sigue vivo.</summary>
    int? ExitCode { get; }

    Task<int> WaitForExitAsync(CancellationToken cancellationToken = default);

    /// <summary>Mata el proceso y sus hijos.</summary>
    void Kill();
}

public interface IProcessRunner
{
    /// <summary>Ejecuta hasta el final, el tiempo límite o la cancelación (en esos casos mata el árbol de procesos).</summary>
    Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default);

    /// <summary>Arranca y devuelve el proceso vivo; <see cref="ProcessRequest.Timeout"/> no aplica.</summary>
    IRunningProcess Start(ProcessRequest request);
}
