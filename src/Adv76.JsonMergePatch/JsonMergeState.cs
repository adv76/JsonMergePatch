using System.Text.Json;

namespace Adv76.JsonMergePatch;

internal readonly record struct StagedError(string Path, string Message);

/// <summary>
/// Collects the staged work for a merge patch while tracking duplicate keys
/// at each nested object level.
/// </summary>
internal sealed class JsonMergeState
{
    private readonly JsonMergeDuplicateKeyHandling _handling;
    private readonly Stack<ObjectScope> _scopes = new();
    private readonly List<string> _path = [];

    private List<JsonMergePatchOperation>? _operations;
    private List<StagedError>? _errors;

    public JsonMergeState(JsonMergeOptions? mergeOptions = null)
    {
        Options = mergeOptions ?? JsonMergeOptions.Default;
        JsonOptions = Options.JsonSerializerOptions ?? JsonSerializerOptions.Default;
        _handling = Options.DuplicateKeyHandling;

        if (_handling is not (JsonMergeDuplicateKeyHandling.LastWins
            or JsonMergeDuplicateKeyHandling.Reject))
        {
            throw new ArgumentOutOfRangeException(nameof(mergeOptions), _handling, null);
        }
    }

    /// <summary>
    /// Gets the options used for the merge patch.
    /// </summary>
    public JsonMergeOptions Options { get; }

    /// <summary>
    /// Gets the resolved serializer options used for the merge patch.
    /// </summary>
    public JsonSerializerOptions JsonOptions { get; }

    /// <summary>
    /// Gets the dotted path to the member currently being parsed.
    /// </summary>
    public string CurrentPath => string.Join('.', _path);

    /// <summary>
    /// Gets the ordered operations for the completed merge patch.
    /// </summary>
    public IReadOnlyList<JsonMergePatchOperation> Operations
    {
        get
        {
            EnsureCompleted();
            return _operations!;
        }
    }

    /// <summary>
    /// Gets the staged errors for the completed merge patch.
    /// </summary>
    public IReadOnlyList<StagedError> Errors
    {
        get
        {
            EnsureCompleted();
            return _errors ?? [];
        }
    }

    /// <summary>
    /// Begins a new object or dictionary scope using default key equality.
    /// </summary>
    public void BeginObject()
    {
        PushScope(new ObjectScope());
    }

    /// <summary>
    /// Begins a new object or dictionary scope with the specified key comparer.
    /// </summary>
    public void BeginObject(IEqualityComparer<object> comparer)
    {
        ArgumentNullException.ThrowIfNull(comparer);

        PushScope(new ObjectScope(comparer));
    }

    private void PushScope(ObjectScope scope)
    {
        if (_operations is not null)
        {
            throw new InvalidOperationException("The merge state has already been completed.");
        }

        if (_scopes.Count > 0 && CurrentScope.CurrentMember is null)
        {
            throw new InvalidOperationException(
                "An object can only be nested inside a member value.");
        }

        _scopes.Push(scope);
    }

    /// <summary>
    /// Ends the current object or dictionary scope and merges its surviving
    /// members into the enclosing member.
    /// </summary>
    public void EndObject()
    {
        if (!_scopes.TryPeek(out var scope))
        {
            throw new InvalidOperationException("No object scope is active.");
        }

        if (scope.CurrentMember is not null)
        {
            throw new InvalidOperationException("The current member has not been ended.");
        }

        _scopes.Pop();

        if (_scopes.TryPeek(out var parent))
        {
            var parentMember = parent.CurrentMember
                ?? throw new InvalidOperationException(
                    "The parent scope does not have an active member.");

            foreach (var member in scope.Members.Values.OrderBy(static member => member.Order))
            {
                parentMember.Append(member);
            }

            parentMember.Append(scope.Errors);
            return;
        }

        var operations = new List<JsonMergePatchOperation>();
        var errors = new List<StagedError>();

        foreach (var member in scope.Members.Values.OrderBy(static member => member.Order))
        {
            operations.AddRange(member.Operations);

            if (member.Errors is { Count: > 0 })
            {
                errors.AddRange(member.Errors);
            }
        }

        if (scope.Errors is { Count: > 0 })
        {
            errors.AddRange(scope.Errors);
        }

        _operations = operations;
        _errors = errors;
    }

    /// <summary>
    /// Begins a member at the current object level.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the member should be parsed. Returns
    /// <see langword="false"/> when the member is a rejected duplicate and
    /// its value must be skipped.
    /// </returns>
    public bool TryBeginMember(object key)
    {
        ArgumentNullException.ThrowIfNull(key);

        var scope = GetActiveScope();
        if (scope.CurrentMember is not null)
        {
            throw new InvalidOperationException("The current member has not been ended.");
        }

        var segment = key.ToString() ?? string.Empty;

        if (_handling == JsonMergeDuplicateKeyHandling.LastWins)
        {
            var changes = new MemberChanges(scope.NextOrder++);

            scope.Members[key] = changes;
            scope.CurrentMember = changes;
            _path.Add(segment);
            return true;
        }

        var newMember = new MemberChanges(scope.NextOrder);

        if (!scope.Members.TryAdd(key, newMember))
        {
            RecordDuplicate(scope, key, GetMemberPath(segment));
            return false;
        }

        scope.NextOrder++;
        scope.CurrentMember = newMember;
        _path.Add(segment);
        return true;
    }

    /// <summary>
    /// Ends the member currently being parsed.
    /// </summary>
    public void EndMember()
    {
        var scope = GetActiveScope();
        if (scope.CurrentMember is null)
        {
            throw new InvalidOperationException("No member is active.");
        }

        scope.CurrentMember = null;
        _path.RemoveAt(_path.Count - 1);
    }

    /// <summary>
    /// Stages an operation for the current member.
    /// </summary>
    public void AddOperation(JsonMergePatchOperation operation)
    {
        GetCurrentMember().Operations.Add(operation);
    }

    /// <summary>
    /// Stages an error for the current member at the current path.
    /// </summary>
    public void AddError(string message)
    {
        AddError(CurrentPath, message);
    }

    /// <summary>
    /// Stages an error for the current member at the specified path.
    /// </summary>
    public void AddError(string path, string message)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(message);

        var member = GetCurrentMember();
        member.Errors ??= [];
        member.Errors.Add(new StagedError(path, message));
    }

    private string GetMemberPath(string segment)
    {
        return _path.Count == 0
            ? segment
            : string.Join('.', [.. _path, segment]);
    }

    private ObjectScope CurrentScope => _scopes.Peek();

    private ObjectScope GetActiveScope()
    {
        if (_operations is not null)
        {
            throw new InvalidOperationException("The merge state has already been completed.");
        }

        if (!_scopes.TryPeek(out var scope))
        {
            throw new InvalidOperationException("No object scope is active.");
        }

        return scope;
    }

    private MemberChanges GetCurrentMember()
    {
        var scope = GetActiveScope();
        return scope.CurrentMember
            ?? throw new InvalidOperationException("No member is active.");
    }

    private void EnsureCompleted()
    {
        if (_operations is null)
        {
            throw new InvalidOperationException("The root object has not been ended.");
        }
    }

    private static void RecordDuplicate(ObjectScope scope, object key, string path)
    {
        scope.DuplicateKeys ??= new HashSet<object>(scope.KeyComparer);
        if (!scope.DuplicateKeys.Add(key))
        {
            return;
        }

        scope.Errors ??= [];
        scope.Errors.Add(
            new StagedError(path, $"Property '{path}' is specified more than once."));
    }

    private sealed class ObjectScope
    {
        public ObjectScope() : this(EqualityComparer<object>.Default) { }

        public ObjectScope(IEqualityComparer<object> comparer)
        {
            KeyComparer = comparer;
            Members = new Dictionary<object, MemberChanges>(KeyComparer);
        }

        internal IEqualityComparer<object> KeyComparer { get; }
        public Dictionary<object, MemberChanges> Members { get; }

        public int NextOrder { get; set; }
        public MemberChanges? CurrentMember { get; set; }
        public HashSet<object>? DuplicateKeys { get; set; }
        public List<StagedError>? Errors { get; set; }
    }

    private sealed class MemberChanges(int order)
    {
        public int Order { get; } = order;
        public List<JsonMergePatchOperation> Operations { get; } = [];
        public List<StagedError>? Errors { get; set; }

        public void Append(MemberChanges other)
        {
            Operations.AddRange(other.Operations);

            if (other.Errors is { Count: > 0 })
            {
                Errors ??= [];
                Errors.AddRange(other.Errors);
            }
        }

        public void Append(List<StagedError>? errors)
        {
            if (errors is not { Count: > 0 })
            {
                return;
            }

            Errors ??= [];
            Errors.AddRange(errors);
        }
    }
}
