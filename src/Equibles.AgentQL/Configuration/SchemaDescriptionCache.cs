namespace Equibles.AgentQL.Configuration;

// Application-lifetime cache for the generated schema description. Owned by
// AgentQLOptions (see its SchemaCache property) so scoped SchemaProvider
// instances share one cached result per container; distinct options instances
// (separate containers, or tests) never share it. The semaphore ensures the
// factory runs once even under concurrent first calls.
internal sealed class SchemaDescriptionCache
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile string _value;

    public async Task<string> GetOrCreate(Func<Task<string>> factory)
    {
        if (_value != null)
            return _value;

        await _gate.WaitAsync();
        try
        {
            _value ??= await factory();
            return _value;
        }
        finally
        {
            _gate.Release();
        }
    }
}
