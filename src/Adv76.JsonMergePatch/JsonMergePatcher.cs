using System.Collections;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Adv76.JsonMergePatch;

/// <summary>
/// This class contains the functions to apply RFC7396 JSON Merge Patch
/// documents to .NET types.
/// </summary>
public static partial class JsonMergePatcher
{
    /// <summary>
    /// Applies a string JSON patch to an object.
    /// </summary>
    /// <param name="obj">The object to patch</param>
    /// <param name="patchString">The JSON patch as a string.</param>
    /// <param name="mergeOptions">The options for the patch.</param>
    /// <typeparam name="T">The type of the object to patch.</typeparam>
    /// <exception cref="JsonMergePatchException">Throws if the patch failed.</exception>
    public static void ApplyTo<T>(ref T obj, string patchString, JsonMergeOptions? mergeOptions = null)
    {
        var result = SafeApplyTo(ref obj, patchString, mergeOptions);
        if (!result.Succeeded)
        {
            throw new JsonMergePatchException("Invalid JSON patch document.", result.Errors);
        }
    }
    
    /// <summary>
    /// Applies a binary JSON patch to an object.
    /// </summary>
    /// <param name="obj">The object to patch</param>
    /// <param name="patchBytes">The JSON patch in UTF-8 bytes.</param>
    /// <param name="mergeOptions">The options for the patch.</param>
    /// <typeparam name="T">The type of the object to patch.</typeparam>
    /// <exception cref="JsonMergePatchException">Throws if the patch failed.</exception>
    public static void ApplyTo<T>(ref T obj, byte[] patchBytes, JsonMergeOptions? mergeOptions = null)
    {
        var result = SafeApplyTo(ref obj, patchBytes, mergeOptions);
        if (!result.Succeeded)
        {
            throw new JsonMergePatchException("Invalid JSON patch document.", result.Errors);
        }
    }
    
    /// <summary>
    /// Applies a string JSON patch to an object.
    /// </summary>
    /// <param name="obj">The object to patch</param>
    /// <param name="patchString">The JSON patch as a string.</param>
    /// <param name="mergeOptions">The options for the patch.</param>
    /// <typeparam name="T">The type of the object to patch.</typeparam>
    /// <returns>A patch result object.</returns>
    public static JsonMergePatchResult SafeApplyTo<T>(ref T obj, string patchString,
        JsonMergeOptions? mergeOptions = null)
    {
        var patchBytes = Encoding.UTF8.GetBytes(patchString);

        return SafeApplyTo(ref obj, patchBytes, mergeOptions);
    }

    /// <summary>
    /// Applies a binary JSON patch to an object.
    /// </summary>
    /// <param name="obj">The object to patch</param>
    /// <param name="patchBytes">The JSON patch in UTF-8 bytes.</param>
    /// <param name="mergeOptions">The options for the patch.</param>
    /// <typeparam name="T">The type of the object to patch.</typeparam>
    /// <returns>A patch result object.</returns>

    public static JsonMergePatchResult SafeApplyTo<T>(ref T obj, byte[] patchBytes,
        JsonMergeOptions? mergeOptions = null)
    {
        ArgumentNullException.ThrowIfNull(obj);
        ArgumentNullException.ThrowIfNull(patchBytes);

        mergeOptions ??= JsonMergeOptions.Default;

        var jsonOptions = mergeOptions.JsonSerializerOptions ?? JsonSerializerOptions.Default;
        var state = new JsonMergeState(mergeOptions.DuplicateKeyHandling);
        var errors = new List<StagedError>();

        var reader = new Utf8JsonReader(patchBytes);
        reader.Read();

        var typeInfo = jsonOptions.GetTypeInfo(obj.GetType());
        if (typeInfo.Kind is JsonTypeInfoKind.Object)
        {
            SafeApplyToObject(ref reader, ref obj, typeInfo, [], mergeOptions, jsonOptions, state);
        }
        else if (typeInfo.Kind is JsonTypeInfoKind.Dictionary)
        {
            SafeApplyToDictionary(ref reader, ref obj, typeInfo, [], mergeOptions, jsonOptions, state);
        }
        else if (typeInfo.Kind is JsonTypeInfoKind.Enumerable or JsonTypeInfoKind.None)
        {
            var converter = jsonOptions.GetConverter(typeof(T));

            try
            {
                var value = ReadValueWithConverter(ref reader, converter, typeof(T), jsonOptions);

                obj = (T)value!;
            }
            catch (Exception e)
            {
                errors.Add(new StagedError("~", $"Invalid value for this property. {e.Message}"));
            }
        }
        else
        {
            throw new InvalidOperationException($"JsonTypeInfoKind {typeInfo.Kind} is not allowed.");
        }

        if (typeInfo.Kind is JsonTypeInfoKind.Object or JsonTypeInfoKind.Dictionary)
        {
            errors.AddRange(state.Errors);
        }

        if (errors.Count > 0)
        {
            var groupedErrors = errors
                .GroupBy(error => error.Path, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => group.Select(error => error.Message).ToArray(),
                    StringComparer.Ordinal);

            return JsonMergePatchResult.Fail(groupedErrors);
        }

        if (typeInfo.Kind is JsonTypeInfoKind.Object or JsonTypeInfoKind.Dictionary)
        {
            foreach (var op in state.Operations)
            {
                op.Apply();
            }
        }

        return JsonMergePatchResult.Success;
    }

    private static void SafeApplyToDictionary<TDict>(ref Utf8JsonReader reader, ref TDict dictionary,
        JsonTypeInfo typeInfo, string[] path, JsonMergeOptions mergeOptions,
        JsonSerializerOptions jsonOptions, JsonMergeState state)
    {
        ArgumentNullException.ThrowIfNull(dictionary);

        state.BeginObject();
        reader.Read();

        if (typeInfo.KeyType is null)
        {
            throw new InvalidOperationException("TypeInfo.KeyType is null on a dictionary.");
        }

        if (typeInfo.ElementType is null)
        {
            throw new InvalidOperationException("TypeInfo.ElementType is null on a dictionary.");
        }

        var keyConverter = jsonOptions.GetConverter(typeInfo.KeyType);
        var elementConverter = jsonOptions.GetConverter(typeInfo.ElementType);
        var elementTypeInfo = jsonOptions.GetTypeInfo(typeInfo.ElementType);

        while (reader.TokenType is not JsonTokenType.EndObject)
        {
            if (reader.TokenType is not JsonTokenType.PropertyName)
            {
                throw new InvalidOperationException("Invalid JSON. Expected property name.");
            }

            object? key;
            try
            {
                key = ReadValueAsPropertyNameWithConverter(
                    ref reader, keyConverter, typeInfo.KeyType, jsonOptions);
            }
            catch (Exception e)
            {
                throw new InvalidOperationException("Dictionary key cannot be null.", e);
            }

            if (key is null)
            {
                throw new InvalidOperationException("Dictionary key cannot be null.");
            }

            var keyPath = key.ToString()!;

            if (!state.TryBeginMember(key, GetPropertyPath(path, keyPath)))
            {
                reader.Skip();
                reader.Read();
                continue;
            }

            reader.Read();

            if (reader.TokenType is JsonTokenType.Null)
            {
                state.AddOperation(new JsonMergePatchOperation((IDictionary)dictionary, key, (object?)null));
            }
            else if (elementTypeInfo.Kind is JsonTypeInfoKind.Object)
            {
                var existing = ((IDictionary)dictionary).Contains(key)
                    ? ((IDictionary)dictionary)[key]
                    : null;

                if (existing is null)
                {
                    var newValue = elementTypeInfo.CreateObject?.Invoke();

                    if (newValue is null)
                    {
                        var pathString = GetPropertyPath(path, keyPath);
                        state.AddError(pathString,
                            $"Property '{pathString}' is null and cannot be created.");
                        reader.Skip();
                    }
                    else
                    {
                        existing = newValue;

                        SafeApplyToObject(ref reader, ref existing, elementTypeInfo,
                            [..path, keyPath], mergeOptions, jsonOptions, state);

                        state.AddOperation(new JsonMergePatchOperation(
                            (IDictionary)dictionary, key, existing));
                    }
                }
                else
                {
                    SafeApplyToObject(ref reader, ref existing, elementTypeInfo,
                        [..path, keyPath], mergeOptions, jsonOptions, state);

                    state.AddOperation(new JsonMergePatchOperation(
                        (IDictionary)dictionary, key, existing));
                }
            }
            else if (elementTypeInfo.Kind is JsonTypeInfoKind.Dictionary)
            {
                var existing = ((IDictionary)dictionary).Contains(key)
                    ? ((IDictionary)dictionary)[key]
                    : null;

                if (existing is null)
                {
                    var newValue = elementTypeInfo.CreateObject?.Invoke();

                    if (newValue is null)
                    {
                        var pathString = GetPropertyPath(path, keyPath);
                        state.AddError(pathString,
                            $"Property '{pathString}' is null and cannot be created.");
                        reader.Skip();
                    }
                    else
                    {
                        existing = newValue;

                        SafeApplyToDictionary(ref reader, ref existing, elementTypeInfo,
                            [..path, keyPath], mergeOptions, jsonOptions, state);

                        state.AddOperation(new JsonMergePatchOperation(
                            (IDictionary)dictionary, key, existing));
                    }
                }
                else
                {
                    SafeApplyToDictionary(ref reader, ref existing, elementTypeInfo,
                        [..path, keyPath], mergeOptions, jsonOptions, state);

                    state.AddOperation(new JsonMergePatchOperation(
                        (IDictionary)dictionary, key, existing));
                }
            }
            else if (elementTypeInfo.Kind is JsonTypeInfoKind.Enumerable or JsonTypeInfoKind.None)
            {
                try
                {
                    var value = ReadValueWithConverter(
                        ref reader, elementConverter, typeInfo.ElementType, jsonOptions);

                    state.AddOperation(new JsonMergePatchOperation((IDictionary)dictionary, key, value));
                }
                catch (Exception e)
                {
                    state.AddError("~", $"Invalid value for this property. {e.Message}");
                }
            }
            else
            {
                throw new InvalidOperationException($"JsonTypeInfoKind {typeInfo.Kind} is not allowed.");
            }

            state.EndMember();
            reader.Read();
        }

        state.EndObject();
    }

    private static void SafeApplyToObject<TObj>(ref Utf8JsonReader reader, ref TObj obj,
        JsonTypeInfo typeInfo, string[] path, JsonMergeOptions mergeOptions,
        JsonSerializerOptions jsonOptions, JsonMergeState state)
    {
        ArgumentNullException.ThrowIfNull(obj);

        state.BeginObject();
        reader.Read();

        while (reader.TokenType is not JsonTokenType.EndObject)
        {
            if (reader.TokenType is not JsonTokenType.PropertyName)
            {
                throw new InvalidOperationException("Invalid JSON. Expected property name.");
            }

            var propertyName = reader.GetString();
            if (propertyName is null)
            {
                throw new InvalidOperationException("Invalid JSON. Property name is null.");
            }

            var pathString = GetPropertyPath(path, propertyName);

            if (!state.TryBeginMember(propertyName, pathString))
            {
                reader.Skip();
                reader.Read();
                continue;
            }

            var jsonProperty = typeInfo.Properties.FirstOrDefault(x => x.Name == propertyName);

            if (jsonProperty is null)
            {
                state.AddError(pathString, $"Property '{pathString}' not found.");
                reader.Skip();
            }
            else if (jsonProperty.Set is null)
            {
                state.AddError(pathString, $"Property '{pathString}' has no setter.");
                reader.Skip();
            }
            else
            {
                var securityPolicy = IsPropertyPatchable(jsonProperty, mergeOptions);

                if (securityPolicy != JsonMergeSecurityPolicy.AllowPatching)
                {
                    if (securityPolicy == JsonMergeSecurityPolicy.BlockPatching)
                    {
                        state.AddError(pathString, $"Patching '{pathString}' is prohibited.");
                    }

                    reader.Skip();
                }
                else
                {
                    reader.Read();

                    var propertyTypeInfo = GetTypeInfo(jsonProperty);

                    if (reader.TokenType is JsonTokenType.Null)
                    {
                        state.AddOperation(new JsonMergePatchOperation(obj, null, jsonProperty.Set));
                    }
                    else if (propertyTypeInfo.Kind is JsonTypeInfoKind.Object)
                    {
                        var currentObjectValue = jsonProperty.Get?.Invoke(obj);

                        if (currentObjectValue is null)
                        {
                            var newObjectValue = propertyTypeInfo.CreateObject?.Invoke();

                            if (newObjectValue is null)
                            {
                                state.AddError(pathString,
                                    $"Property '{pathString}' is null and cannot be created.");
                                reader.Skip();
                            }
                            else
                            {
                                state.AddOperation(new JsonMergePatchOperation(
                                    obj, newObjectValue, jsonProperty.Set));

                                currentObjectValue = newObjectValue;

                                SafeApplyToObject(ref reader, ref currentObjectValue, propertyTypeInfo,
                                    [..path, propertyName], mergeOptions, jsonOptions, state);
                            }
                        }
                        else
                        {
                            SafeApplyToObject(ref reader, ref currentObjectValue, propertyTypeInfo,
                                [..path, propertyName], mergeOptions, jsonOptions, state);
                        }
                    }
                    else if (propertyTypeInfo.Kind is JsonTypeInfoKind.Dictionary)
                    {
                        var currentDictionaryValue = jsonProperty.Get?.Invoke(obj);

                        if (currentDictionaryValue is null)
                        {
                            var newDictionaryValue = propertyTypeInfo.CreateObject?.Invoke();

                            if (newDictionaryValue is null)
                            {
                                state.AddError(pathString,
                                    $"Property '{pathString}' is null and cannot be created.");
                                reader.Skip();
                            }
                            else
                            {
                                state.AddOperation(new JsonMergePatchOperation(
                                    obj, newDictionaryValue, jsonProperty.Set));

                                currentDictionaryValue = newDictionaryValue;

                                SafeApplyToDictionary(ref reader, ref currentDictionaryValue,
                                    propertyTypeInfo, [..path, propertyName], mergeOptions,
                                    jsonOptions, state);
                            }
                        }
                        else
                        {
                            SafeApplyToDictionary(ref reader, ref currentDictionaryValue,
                                propertyTypeInfo, [..path, propertyName], mergeOptions,
                                jsonOptions, state);
                        }
                    }
                    else if (propertyTypeInfo.Kind is JsonTypeInfoKind.Enumerable or JsonTypeInfoKind.None)
                    {
                        var converter = jsonProperty.CustomConverter
                            ?? jsonOptions.GetConverter(jsonProperty.PropertyType);

                        try
                        {
                            var value = ReadValueWithConverter(
                                ref reader, converter, jsonProperty.PropertyType, jsonOptions);

                            state.AddOperation(new JsonMergePatchOperation(obj, value, jsonProperty.Set));
                        }
                        catch (Exception e)
                        {
                            state.AddError(pathString,
                                $"Invalid value for property '{pathString}'. {e.Message}");
                        }
                    }
                    else
                    {
                        throw new InvalidOperationException($"JsonTypeInfoKind {typeInfo.Kind} is not allowed.");
                    }
                }
            }

            state.EndMember();
            reader.Read();
        }

        state.EndObject();
    }

    private static JsonMergeSecurityPolicy IsPropertyPatchable(JsonPropertyInfo propertyInfo,
        JsonMergeOptions mergeOptions)
    {
        if (propertyInfo.AttributeProvider is null)
        {
            return mergeOptions.SecurityPolicy;
        }

        var attributes =
            propertyInfo.AttributeProvider.GetCustomAttributes(typeof(JsonMergePropertySecurityAttribute), true);
        if (attributes.Length > 0 && attributes[^1] is JsonMergePropertySecurityAttribute attribute)
        {
            return attribute.Policy;
        }

        return mergeOptions.SecurityPolicy;
    }

    private static string GetPropertyPath(string[] path, string propertyName)
    {
        return string.Join('.', [..path, propertyName]);
    }

    private static string GetPropertyPath(string[] path)
    {
        return string.Join('.', path);
    }
}
