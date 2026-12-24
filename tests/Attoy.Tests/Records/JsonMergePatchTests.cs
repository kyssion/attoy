using System.Text;
using Attoy.Core.Records;

namespace Attoy.Tests.Records;

[TestClass]
public sealed class JsonMergePatchTests
{
    private static byte[] B(string json) => Encoding.UTF8.GetBytes(json);

    [TestMethod]
    public void Nested_object_edit_keeps_unknown_fields_and_other_siblings()
    {
        var current = B("""{"name":"db1","address":"a","extra":{"x":1},"tags":["prod"]}""");
        var before = B("""{"name":"db1","address":"a"}""");
        var after = B("""{"name":"db2","address":"a"}""");
        var result = JsonMergePatch.ApplyPatch(current, before, after);
        StringAssert.Contains(Encoding.UTF8.GetString(result), "\"name\":\"db2\"");
        StringAssert.Contains(Encoding.UTF8.GetString(result), "\"extra\":{\"x\":1}");
        StringAssert.Contains(Encoding.UTF8.GetString(result), "\"tags\":[\"prod\"]");
    }

    [TestMethod]
    public void Removing_a_field_deletes_it_but_keeps_unknown_fields()
    {
        var current = B("""{"a":1,"b":2,"unknown":true}""");
        var before = B("""{"a":1,"b":2}""");
        var after = B("""{"a":1}""");
        var result = Encoding.UTF8.GetString(JsonMergePatch.ApplyPatch(current, before, after));
        Assert.AreEqual("""{"a":1,"unknown":true}""", result);
    }

    [TestMethod]
    public void Arrays_are_atomic_and_stale_edit_conflicts()
    {
        var before = B("""{"tags":["a"]}""");
        var after = B("""{"tags":["a","b"]}""");
        // Someone else changed the array: our edit must not silently overwrite it.
        var current = B("""{"tags":["a","c"]}""");
        Assert.ThrowsExactly<ConfigConflictException>(() => JsonMergePatch.ApplyPatch(current, before, after));
    }

    [TestMethod]
    public void Unchanged_edit_is_noop_and_changed_field_on_same_baseline_applies()
    {
        var before = B("""{"a":1,"b":2}""");
        var current = B("""{"a":9,"b":2,"new":1}""");
        var after = B("""{"a":1,"b":3}""");
        var result = Encoding.UTF8.GetString(JsonMergePatch.ApplyPatch(current, before, after));
        Assert.AreEqual("""{"a":9,"b":3,"new":1}""", result);

        var beforeSame = B("""{"a":1}""");
        var afterSame = B("""{"a":1}""");
        var unchanged = B("""{"a":1,"other":2}""");
        Assert.AreSame(unchanged, JsonMergePatch.ApplyPatch(unchanged, beforeSame, afterSame));
    }

    [TestMethod]
    public void SameJson_compares_structurally_and_treats_null_and_empty_as_equal()
    {
        Assert.IsTrue(JsonMergePatch.SameJson(B("""{"a":1,"b":[2,3]}"""), B("""{"b":[2,3],"a":1}""")));
        Assert.IsFalse(JsonMergePatch.SameJson(B("""{"a":1}"""), B("""{"a":2}""")));
        Assert.IsTrue(JsonMergePatch.SameJson(null, []));
        Assert.IsFalse(JsonMergePatch.SameJson(null, B("null")));
    }
}
