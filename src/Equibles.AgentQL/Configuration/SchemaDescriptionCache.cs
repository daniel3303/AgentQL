using System.Collections.Concurrent;

namespace Equibles.AgentQL.Configuration;

// Application-lifetime cache for the generated schema description. Owned by
// AgentQLOptions (see its SchemaCache property) so scoped SchemaProvider
// instances share one cached result per container; distinct options instances
// (separate containers, or tests) never share it. Keyed by DbContext CLR type
// because DI hands the last-registered options singleton to every provider —
// a host that registers two contexts must not see one context's schema served
// for the other. The semaphore ensures a factory runs once even under
// concurrent first calls; a failed factory caches nothing and is retried.
internal sealed class SchemaDescriptionCache
{
    private readonly ConcurrentDictionary<Type, string> _values = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<string> GetOrCreate(Type contextType, Func<Task<string>> factory)
    {
        if (_values.TryGetValue(contextType, out var cached))
            return cached;

        await _gate.WaitAsync();
        try
        {
            if (_values.TryGetValue(contextType, out cached))
                return cached;

            var value = await factory();
            _values[contextType] = value;
            return value;
        }
        finally
        {
            _gate.Release();
        }
    }
}
