using System.Text.Json.Serialization;

namespace Paperless.Domain;

[JsonConverter(typeof(JsonStringEnumConverter<OcrStatus>))]
public enum OcrStatus
{
    NotRequested,
    Pending,
    Done,
    Failed
}
