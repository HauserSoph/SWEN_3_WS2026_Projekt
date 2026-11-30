using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Paperless.Contracts;

namespace Paperless.OcrWorker;

public sealed class ElasticsearchTextIndex(HttpClient client)
{
    public async Task InitializeAsync(CancellationToken ct)
    {
        string index = DocumentSearchIndex.Name;
        var mapping = new
        {
            properties = new Dictionary<string, object>
            {
                [DocumentSearchIndex.OcrTextField] = new { type = "text" }
            }
        };

        using HttpResponseMessage update = await client.PutAsJsonAsync($"{index}/_mapping", mapping, ct);
        if (update.StatusCode != HttpStatusCode.NotFound)
        {
            update.EnsureSuccessStatusCode();
            return;
        }

        using HttpResponseMessage create = await client.PutAsJsonAsync(index, new { mappings = mapping }, ct);
        if (create.StatusCode == HttpStatusCode.BadRequest)
        {
            // The metadata worker may have created the index in the meantime.
            JsonElement error = await create.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            if (error.TryGetProperty("error", out JsonElement details)
                && details.TryGetProperty("type", out JsonElement type)
                && type.GetString() == "resource_already_exists_exception")
            {
                using HttpResponseMessage retry = await client.PutAsJsonAsync($"{index}/_mapping", mapping, ct);
                retry.EnsureSuccessStatusCode();
                return;
            }
        }

        create.EnsureSuccessStatusCode();
    }

    public async Task StoreAsync(Guid documentId, string text, CancellationToken ct)
    {
        var request = new
        {
            doc = new Dictionary<string, string> { [DocumentSearchIndex.OcrTextField] = text },
            doc_as_upsert = true
        };
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            $"{DocumentSearchIndex.Name}/_update/{documentId:D}?retry_on_conflict=3", request, ct);
        response.EnsureSuccessStatusCode();
    }
}
