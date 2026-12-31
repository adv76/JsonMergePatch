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

    private List<JsonMergePatchOperation>? _operations;
    private List<StagedError>? _errors;

    public JsonMergeState(JsonMergeDuplicateKeyHandling handling)
    {
        if (handling is not (JsonMergeDuplicateKeyHandling.LastWins
            or JsonMergeDuplicateKeyHandling.Reject))
        {
            throw new ArgumentOutOfRangeException(nameof(handling), handling, null);
        }

        _handling = handling;
    }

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
    /// Begins a new object or dictionary scope.
    /// </summary>
    public void BeginObject()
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

        _scopes.Push(new ObjectScope());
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
    public bool TryBeginMember(string key, string path)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(path);

        var scope = GetActiveScope();
        if (scope.CurrentMember is not null)
        {
            throw new InvalidOperationException("The current member has not been ended.");
        }

        if (_handling == JsonMergeDuplicateKeyHandling.LastWins)
        {
            var changes = new MemberChanges(scope.NextOrder++);

            scope.Members[key] = changes;
            scope.CurrentMember = changes;
            return true;
        }

        var newMember = new MemberChanges(scope.NextOrder);

        if (!scope.Members.TryAdd(key, newMember))
        {
            RecordDuplicate(scope, key, path);
            return false;
        }

        scope.NextOrder++;
        scope.CurrentMember = newMember;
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
    }

    /// <summary>
    /// Stages an operation for the current member.
    /// </summary>
    public void AddOperation(JsonMergePatchOperation operation)
    {
        GetCurrentMember().Operations.Add(operation);
    }

    /// <summary>
    /// Stages an error for the current member.
    /// </summary>
    public void AddError(string path, string message)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(message);

        var member = GetCurrentMember();
        member.Errors ??= [];
        member.Errors.Add(new StagedError(path, message));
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

    private static void RecordDuplicate(ObjectScope scope, string key, string path)
    {
        scope.DuplicateKeys ??= new HashSet<string>(StringComparer.Ordinal);
        if (!scope.DuplicateKeys.Add(key))
        {
            return;
        }

        scope.Errors ??= [];
        scope.Errors.Add(
            new StagedError(path, $"Property {path} is specified more than once."));
    }

    private sealed class ObjectScope
    {
        public Dictionary<string, MemberChanges> Members { get; } =
            new(StringComparer.Ordinal);

        public int NextOrder { get; set; }
        public MemberChanges? CurrentMember { get; set; }
        public HashSet<string>? DuplicateKeys { get; set; }
        public List<StagedError>? Errors { get; set; }
    }

    private sealed class MemberChanges
    {
        public MemberChanges(int order)
        {
            Order = order;
        }

        public int Order { get; }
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
