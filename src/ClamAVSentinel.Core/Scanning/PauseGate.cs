namespace ClamAVSentinel.Core.Scanning;

/// <summary>Compuerta asíncrona: abierta deja pasar; cerrada hace esperar hasta abrirla o cancelar.</summary>
internal sealed class PauseGate
{
    private readonly object _lock = new();
    private TaskCompletionSource _open = NewOpen();

    public bool IsPaused
    {
        get
        {
            lock (_lock)
            {
                return !_open.Task.IsCompleted;
            }
        }
    }

    public void Pause()
    {
        lock (_lock)
        {
            if (_open.Task.IsCompleted)
            {
                _open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
    }

    public void Resume()
    {
        lock (_lock)
        {
            _open.TrySetResult();
        }
    }

    public Task WaitAsync(CancellationToken cancellationToken)
    {
        Task task;
        lock (_lock)
        {
            task = _open.Task;
        }
        return task.IsCompleted ? Task.CompletedTask : task.WaitAsync(cancellationToken);
    }

    private static TaskCompletionSource NewOpen()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.SetResult();
        return tcs;
    }
}
