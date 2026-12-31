using System.Text;
using Adv76.JsonMergePatch.Test.TestClasses;

namespace Adv76.JsonMergePatch.Test;

[TestClass]
public sealed class DuplicateKeyHandlingTests
{
    private static JsonMergeOptions Options(JsonMergeDuplicateKeyHandling handling)
        => new() { DuplicateKeyHandling = handling };

    [TestMethod]
    public void DuplicateScalar_DefaultOptions_UsesLastWins()
    {
        var obj = new SimpleModel { String1 = "initial" };

        var result = JsonMergePatcher.SafeApplyTo(
            ref obj, """{"String1":"first","String1":"last"}""");

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual("last", obj.String1);
    }

    [TestMethod]
    [DataRow(JsonMergeDuplicateKeyHandling.LastWins)]
    [DataRow(JsonMergeDuplicateKeyHandling.Reject)]
    public void DuplicateScalar_UsesConfiguredHandling(JsonMergeDuplicateKeyHandling handling)
    {
        var obj = new SimpleModel { String1 = "initial" };

        var result = JsonMergePatcher.SafeApplyTo(
            ref obj, """{"String1":"first","String1":"last"}""", Options(handling));

        if (handling == JsonMergeDuplicateKeyHandling.LastWins)
        {
            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual("last", obj.String1);
        }
        else
        {
            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual("initial", obj.String1);
            AssertSingleError(result, "String1");
        }
    }

    [TestMethod]
    [DataRow(JsonMergeDuplicateKeyHandling.LastWins)]
    [DataRow(JsonMergeDuplicateKeyHandling.Reject)]
    public void DuplicateObject_DiscardsEarlierMergesOrRejects(JsonMergeDuplicateKeyHandling handling)
    {
        var obj = new DuplicateTestRoot
        {
            Child = new DuplicateTestChild { A = "keep", X = 1, Y = 2 }
        };
        var patch = """{"Child":{"X":10},"Child":{"Y":20}}""";

        var result = JsonMergePatcher.SafeApplyTo(ref obj, patch, Options(handling));

        if (handling == JsonMergeDuplicateKeyHandling.LastWins)
        {
            Assert.IsTrue(result.Succeeded);
            Assert.IsNotNull(obj.Child);
            Assert.AreEqual("keep", obj.Child.A);
            Assert.AreEqual(1, obj.Child.X);
            Assert.AreEqual(20, obj.Child.Y);
        }
        else
        {
            Assert.IsFalse(result.Succeeded);
            Assert.IsNotNull(obj.Child);
            Assert.AreEqual("keep", obj.Child.A);
            Assert.AreEqual(1, obj.Child.X);
            Assert.AreEqual(2, obj.Child.Y);
            AssertSingleError(result, "Child");
        }
    }

    [TestMethod]
    [DataRow(JsonMergeDuplicateKeyHandling.LastWins)]
    [DataRow(JsonMergeDuplicateKeyHandling.Reject)]
    public void DuplicateObjectWithNullBetween_UsesOnlyLastOccurrenceOrRejects(
        JsonMergeDuplicateKeyHandling handling)
    {
        var obj = new DuplicateTestRoot
        {
            Child = new DuplicateTestChild { A = "keep", X = 1, Y = 2 }
        };
        var patch = """
            {"Child":{"X":10,"Y":11},"Child":null,"Child":{"Y":20}}
            """;

        var result = JsonMergePatcher.SafeApplyTo(ref obj, patch, Options(handling));

        if (handling == JsonMergeDuplicateKeyHandling.LastWins)
        {
            Assert.IsTrue(result.Succeeded);
            Assert.IsNotNull(obj.Child);
            Assert.AreEqual("keep", obj.Child.A);
            Assert.AreEqual(1, obj.Child.X);
            Assert.AreEqual(20, obj.Child.Y);
        }
        else
        {
            Assert.IsFalse(result.Succeeded);
            Assert.IsNotNull(obj.Child);
            Assert.AreEqual("keep", obj.Child.A);
            Assert.AreEqual(1, obj.Child.X);
            Assert.AreEqual(2, obj.Child.Y);
            AssertSingleError(result, "Child");
        }
    }

    [TestMethod]
    [DataRow(JsonMergeDuplicateKeyHandling.LastWins)]
    [DataRow(JsonMergeDuplicateKeyHandling.Reject)]
    public void DuplicateObject_CreatingNullSubobject_DiscardsEarlierCreationOrRejects(
        JsonMergeDuplicateKeyHandling handling)
    {
        var obj = new DuplicateTestRoot();
        var patch = """{"Child":{"X":1,"Y":2},"Child":{"Y":3}}""";

        var result = JsonMergePatcher.SafeApplyTo(ref obj, patch, Options(handling));

        if (handling == JsonMergeDuplicateKeyHandling.LastWins)
        {
            Assert.IsTrue(result.Succeeded);
            Assert.IsNotNull(obj.Child);
            Assert.AreEqual(0, obj.Child.X);
            Assert.AreEqual(3, obj.Child.Y);
        }
        else
        {
            Assert.IsFalse(result.Succeeded);
            Assert.IsNull(obj.Child);
            AssertSingleError(result, "Child");
        }
    }

    [TestMethod]
    [DataRow(JsonMergeDuplicateKeyHandling.LastWins)]
    [DataRow(JsonMergeDuplicateKeyHandling.Reject)]
    public void DuplicateObject_ValidationErrorInEarlierOccurrence_IsDiscardedOrReported(
        JsonMergeDuplicateKeyHandling handling)
    {
        var obj = new DuplicateTestRoot
        {
            Child = new DuplicateTestChild { X = 1, Y = 2 }
        };
        var patch = """{"Child":{"NoSuchProperty":1},"Child":{"Y":20}}""";

        var result = JsonMergePatcher.SafeApplyTo(ref obj, patch, Options(handling));

        if (handling == JsonMergeDuplicateKeyHandling.LastWins)
        {
            Assert.IsTrue(result.Succeeded);
            Assert.IsNotNull(obj.Child);
            Assert.AreEqual(1, obj.Child.X);
            Assert.AreEqual(20, obj.Child.Y);
        }
        else
        {
            Assert.IsFalse(result.Succeeded);
            Assert.IsNotNull(obj.Child);
            Assert.AreEqual(1, obj.Child.X);
            Assert.AreEqual(2, obj.Child.Y);
            Assert.IsNotNull(result.Errors);
            Assert.HasCount(2, result.Errors);
            AssertSingleError(result, "Child");
            AssertSingleError(result, "Child.NoSuchProperty");
        }
    }

    [TestMethod]
    [DataRow(JsonMergeDuplicateKeyHandling.LastWins)]
    [DataRow(JsonMergeDuplicateKeyHandling.Reject)]
    public void DuplicateAcrossSiblingObjects_IsAllowed(JsonMergeDuplicateKeyHandling handling)
    {
        var obj = new DuplicateTestRoot
        {
            First = new DuplicateTestChild(),
            Second = new DuplicateTestChild()
        };
        var patch = """{"First":{"A":"one"},"Second":{"A":"two"}}""";

        var result = JsonMergePatcher.SafeApplyTo(ref obj, patch, Options(handling));

        Assert.IsTrue(result.Succeeded);
        Assert.IsNotNull(obj.First);
        Assert.IsNotNull(obj.Second);
        Assert.AreEqual("one", obj.First.A);
        Assert.AreEqual("two", obj.Second.A);
    }

    [TestMethod]
    [DataRow(JsonMergeDuplicateKeyHandling.LastWins)]
    [DataRow(JsonMergeDuplicateKeyHandling.Reject)]
    public void DuplicateInsideArrayValue_IsNotInspected(JsonMergeDuplicateKeyHandling handling)
    {
        var obj = new DuplicateTestRoot();
        var patch = """{"Items":[{"a":1,"a":2}]}""";

        var result = JsonMergePatcher.SafeApplyTo(ref obj, patch, Options(handling));

        Assert.IsTrue(result.Succeeded);
        Assert.HasCount(1, obj.Items);
        Assert.AreEqual(2, obj.Items[0]["a"]);
    }

    [TestMethod]
    [DataRow(JsonMergeDuplicateKeyHandling.LastWins)]
    [DataRow(JsonMergeDuplicateKeyHandling.Reject)]
    public void IntKeyedDictionary_NamesThatConvertToSameKey_UseConfiguredHandling(
        JsonMergeDuplicateKeyHandling handling)
    {
        var obj = new DuplicateTestRoot
        {
            IntValues = { [1] = 0 }
        };
        var patch = """{"IntValues":{"1":10,"01":20}}""";

        var result = JsonMergePatcher.SafeApplyTo(ref obj, patch, Options(handling));

        if (handling == JsonMergeDuplicateKeyHandling.LastWins)
        {
            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(20, obj.IntValues[1]);
        }
        else
        {
            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(0, obj.IntValues[1]);
            AssertSingleError(result, "IntValues.1");
        }
    }

    [TestMethod]
    [DataRow(JsonMergeDuplicateKeyHandling.LastWins)]
    [DataRow(JsonMergeDuplicateKeyHandling.Reject)]
    public void StringKeyedDictionary_SimilarNames_AreDistinct(JsonMergeDuplicateKeyHandling handling)
    {
        var obj = new DuplicateTestRoot();
        var patch = """{"Values":{"1":10,"01":20}}""";

        var result = JsonMergePatcher.SafeApplyTo(ref obj, patch, Options(handling));

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(10, obj.Values["1"]);
        Assert.AreEqual(20, obj.Values["01"]);
    }

    [TestMethod]
    [DataRow(JsonMergeDuplicateKeyHandling.LastWins)]
    [DataRow(JsonMergeDuplicateKeyHandling.Reject)]
    public void DuplicateDictionaryKey_UsesConfiguredHandling(JsonMergeDuplicateKeyHandling handling)
    {
        var obj = new DuplicateTestRoot
        {
            IntValues = { [1] = 0 }
        };
        var patch = """{"IntValues":{"1":10,"1":20}}""";

        var result = JsonMergePatcher.SafeApplyTo(ref obj, patch, Options(handling));

        if (handling == JsonMergeDuplicateKeyHandling.LastWins)
        {
            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(20, obj.IntValues[1]);
        }
        else
        {
            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(0, obj.IntValues[1]);
            AssertSingleError(result, "IntValues.1");
        }
    }

    [TestMethod]
    [DataRow(JsonMergeDuplicateKeyHandling.LastWins)]
    [DataRow(JsonMergeDuplicateKeyHandling.Reject)]
    public void DuplicateKeysAtMultipleLevels_ReportsOrReplacesIndependently(
        JsonMergeDuplicateKeyHandling handling)
    {
        var obj = new DuplicateTestRoot
        {
            Name = "initial-name",
            Child = new DuplicateTestChild { X = 1, Y = 2 }
        };
        var patch = """
            {
              "Name":"first",
              "Name":"last",
              "Child":{"Y":10},
              "Child":{"X":20}
            }
            """;

        var result = JsonMergePatcher.SafeApplyTo(ref obj, patch, Options(handling));

        if (handling == JsonMergeDuplicateKeyHandling.LastWins)
        {
            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual("last", obj.Name);
            Assert.IsNotNull(obj.Child);
            Assert.AreEqual(20, obj.Child.X);
            Assert.AreEqual(2, obj.Child.Y);
        }
        else
        {
            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual("initial-name", obj.Name);
            Assert.IsNotNull(obj.Child);
            Assert.AreEqual(1, obj.Child.X);
            Assert.AreEqual(2, obj.Child.Y);
            Assert.IsNotNull(result.Errors);
            Assert.HasCount(2, result.Errors);
            AssertSingleError(result, "Name");
            AssertSingleError(result, "Child");
        }
    }

    [TestMethod]
    [DataRow(JsonMergeDuplicateKeyHandling.LastWins)]
    [DataRow(JsonMergeDuplicateKeyHandling.Reject)]
    public void DuplicateDictionaryKey_BytePatch_UsesConfiguredHandling(
        JsonMergeDuplicateKeyHandling handling)
    {
        var obj = new DuplicateTestRoot
        {
            IntValues = { [1] = 0 }
        };
        var patch = Encoding.UTF8.GetBytes("""{"IntValues":{"1":10,"1":20}}""");

        var result = JsonMergePatcher.SafeApplyTo(ref obj, patch, Options(handling));

        if (handling == JsonMergeDuplicateKeyHandling.LastWins)
        {
            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(20, obj.IntValues[1]);
        }
        else
        {
            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(0, obj.IntValues[1]);
            AssertSingleError(result, "IntValues.1");
        }
    }

    private static void AssertSingleError(JsonMergePatchResult result, string path)
    {
        Assert.IsFalse(result.Succeeded);
        Assert.IsNotNull(result.Errors);
        Assert.IsTrue(result.Errors.ContainsKey(path), $"Expected an error at '{path}'.");
        Assert.HasCount(1, result.Errors[path]);
    }
}

internal sealed class DuplicateTestRoot
{
    public string? Name { get; set; }
    public DuplicateTestChild? Child { get; set; }
    public DuplicateTestChild? First { get; set; }
    public DuplicateTestChild? Second { get; set; }
    public Dictionary<string, int> Values { get; set; } = [];
    public Dictionary<int, int> IntValues { get; set; } = [];
    public List<Dictionary<string, int>> Items { get; set; } = [];
}

internal sealed class DuplicateTestChild
{
    public string? A { get; set; }
    public string? B { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
}
