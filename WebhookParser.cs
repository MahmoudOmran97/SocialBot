using System.Text.Json.Nodes;

namespace SocialBot;

public static class WebhookParser
{
    public static IEnumerable<Incoming> Parse(JsonNode root)
    {
        var type = (string?)root["object"];
        foreach (var entry in Items(root["entry"]))
        {
            var entryId = (string?)entry["id"] ?? "";

            // Messenger
            foreach (var m in Items(entry["messaging"]))
            {
                var msg = m["message"];
                if (msg is null || (bool?)msg["is_echo"] == true) continue;
                if ((string?)msg["text"] is { } text)
                    yield return new(Source.Messenger, entryId, (string)m["sender"]!["id"]!, (string)msg["mid"]!, text);
            }

            foreach (var change in Items(entry["changes"]))
            {
                var v = change["value"];
                if (v is null) continue;

                // تعليقات الصفحة (مع تجاهل ردود الصفحة نفسها لمنع اللوب)
                if (type == "page" && (string?)change["field"] == "feed"
                    && (string?)v["item"] == "comment" && (string?)v["verb"] == "add"
                    && (string?)v["from"]?["id"] != entryId
                    && (string?)v["message"] is { } comment)
                {
                    var id = (string)v["comment_id"]!;
                    yield return new(Source.Comment, entryId, id, id, comment);
                }

                // WhatsApp
                if (type != "whatsapp_business_account") continue;
                var phoneId = (string?)v["metadata"]?["phone_number_id"] ?? "";
                foreach (var w in Items(v["messages"]))
                    if ((string?)w["text"]?["body"] is { } body)
                        yield return new(Source.WhatsApp, phoneId, (string)w["from"]!, (string)w["id"]!, body);
            }
        }
    }

    private static IEnumerable<JsonNode> Items(JsonNode? node) =>
        node is JsonArray a ? a.OfType<JsonNode>() : [];
}
