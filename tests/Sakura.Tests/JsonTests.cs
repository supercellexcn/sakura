using System.Collections.Generic;
using Sakura.Core.Json;

namespace Sakura.Tests
{
    internal static class JsonTests
    {
        public static void Run()
        {
            TestRunner.Section("JSON 读写与原子写入");
            const string text = "{\"a\":1,\"b\":\"中文\\n\\u4e2d\",\"c\":[true,false,null,1.5,-2e3],\"d\":{\"x\":\"y\"}}";
            JsonObject root = JsonParser.Parse(text).ObjectValue;
            TestRunner.Equal(root.GetInt("a"), 1, "整数解析");
            TestRunner.Equal(root.GetString("b"), "中文\n中", "字符串转义与 \\u 解析");
            List<JsonValue> c = root.GetArray("c");
            TestRunner.Equal(c.Count, 5, "数组长度");
            TestRunner.Equal(c[0].AsBool(), true, "true");
            TestRunner.Equal(c[2].IsNull, true, "null");
            TestRunner.Close(c[3].AsDouble(), 1.5, 0, "小数");
            TestRunner.Close(c[4].AsDouble(), -2000, 0, "科学计数法");
            TestRunner.Equal(root.GetObject("d").GetString("x"), "y", "嵌套对象");

            string compact = JsonWriter.Serialize(root);
            JsonObject again = JsonParser.Parse(compact).ObjectValue;
            TestRunner.Equal(again.GetString("b"), "中文\n中", "序列化往返");
            TestRunner.Check(!JsonParser.TryParse("{bad}", out _), "非法 JSON 被拒绝");
        }
    }
}
