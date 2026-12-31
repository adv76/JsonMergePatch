# Behaviors

## Duplicate properties

A JSON object can technically contain the same property more than once. `JsonMergeOptions.DuplicateKeyHandling` controls how this is handled:

- `LastWins` (default): earlier occurrences of the property are discarded and only the last occurrence is merged.
- `Reject`: the patch fails and reports an error for the duplicate property.

```csharp
var options = new JsonMergeOptions
{
    DuplicateKeyHandling = JsonMergeDuplicateKeyHandling.Reject
};

var result = JsonMergePatcher.SafeApplyTo(ref obj, patch, options);
```

### Nested objects

Duplicate detection is scoped to a single object or dictionary level.

- With `LastWins`, a duplicate nested object discards the earlier occurrence entirely, including any nested changes or errors from it.
- The same property name in sibling objects is not a duplicate.
- Duplicate keys inside arrays are not inspected and follow normal `System.Text.Json` behavior.

```json
{
    "Child": { "X": 10 },
    "Child": { "Y": 20 }
}
```

With `LastWins`, only `"Y": 20` is applied. With `Reject`, the patch fails with an error at path `Child`.

### Dictionary keys

Dictionary keys are compared after conversion to the dictionary's key type. For example, with an `int`-keyed dictionary, `"1"` and `"01"` both convert to the key `1` and are treated as duplicates.

### Atomic failure

Patching stages changes and only applies them when no errors were encountered. If the patch fails, including because of `Reject`, the target object is left unchanged. Errors are keyed by dotted property path, such as `Child.NoSuchProperty`.

## Object creation defaults

> [!IMPORTANT]
> When a nested object is created because its target is `null` or missing, any properties not supplied in the patch are set to their default values (`0`, `false`, `null`, and so on). Existing objects are not reset: patching an existing object only changes the supplied properties and leaves all other properties untouched.

For example, if `obj.Child` is `null` and the patch is:

```json
{ "Child": { "Y": 20 } }
```

the newly created `Child` has `Y = 20` and all other properties at their default values.

## Security policies

`JsonMergeOptions.SecurityPolicy` sets the default policy for properties without a `[JsonMergePropertySecurity]` attribute:

- `JsonMergeSecurityPolicy.AllowPatching` (default): the property can be patched.
- `JsonMergeSecurityPolicy.BlockPatching`: the patch fails if it attempts to update the property.
- `JsonMergeSecurityPolicy.SkipSilently`: the property is ignored and the patch succeeds.

Use `JsonMergeOptions.Strict` to block all properties by default, then opt individual properties back in with an attribute:

```csharp
public class User
{
    public string Name { get; set; } = "";

    [JsonMergePropertySecurity(Policy = JsonMergeSecurityPolicy.AllowPatching)]
    public string DisplayName { get; set; } = "";

    [JsonMergePropertySecurity(Policy = JsonMergeSecurityPolicy.SkipSilently)]
    public string PasswordHash { get; set; } = "";
}
```

```csharp
var options = JsonMergeOptions.Strict;
```

A property attribute always overrides the default `SecurityPolicy` from `JsonMergeOptions`.

The OpenAPI integration hides properties that are not patchable (`BlockPatching` or `SkipSilently`) from generated schemas.
