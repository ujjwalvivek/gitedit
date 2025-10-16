namespace GitEdit.Core;

public readonly record struct RepositoryOperation(
    long Generation,
    CancellationToken CancellationToken);

/// <summary>
/// Makes the latest repository operation authoritative and cancels older
/// Git reads or rewrites so late results cannot replace newer UI state.
/// </summary>
public sealed class RepositoryOperationGate : IDisposable
{
    private readonly object _sync = new();
    private CancellationTokenSource? _activeCancellation;
    private long _generation;

    public RepositoryOperation Begin()
    {
        CancellationTokenSource? previous;
        RepositoryOperation operation;

        lock (_sync)
        {
            previous = _activeCancellation;
            _activeCancellation = new CancellationTokenSource();
            _generation++;
            operation = new(_generation, _activeCancellation.Token);
        }

        previous?.Cancel();
        return operation;
    }

    public bool IsCurrent(RepositoryOperation operation)
    {
        lock (_sync)
        {
            return operation.Generation == _generation &&
                _activeCancellation is not null &&
                !operation.CancellationToken.IsCancellationRequested;
        }
    }

    public void Cancel()
    {
        CancellationTokenSource? active;

        lock (_sync)
        {
            active = _activeCancellation;
            _activeCancellation = null;
            _generation++;
        }

        active?.Cancel();
    }

    public void Dispose()
    {
        CancellationTokenSource? active;

        lock (_sync)
        {
            active = _activeCancellation;
            _activeCancellation = null;
            _generation++;
        }

        active?.Cancel();
        active?.Dispose();
    }
}
