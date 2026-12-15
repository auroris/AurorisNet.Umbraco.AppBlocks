using System.Text;
using System.Text.Json;
using AurorisNet.AppBlocks.Api;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace AurorisNet.AppBlocks.Procedures;

internal sealed record BoundParameters(Dictionary<string, object?> Values, JsonElement? Body);

internal static class ParameterBinder
{
    // Umbraco can populate IFormFeature while resolving a website request, before dispatch.
    internal static async Task LimitAsync(HttpContext http, RequestDelegate next, string path, int maximum)
    {
        var request = http.Request;
        if (!HttpMethods.IsPost(request.Method) || !request.Path.StartsWithSegments(path))
        {
            await next(http);
            return;
        }
        var original = request.Body;
        request.Body = new LimitedStream(original, maximum);
        try { await next(http); }
        catch (BadHttpRequestException e) when (e.StatusCode == 413 && !http.Response.HasStarted)
        {
            http.Response.Headers.CacheControl = "no-store";
            await ProcedureRunner.Problem(413).ExecuteAsync(http);
        }
        finally { request.Body = original; }
    }

    internal static async Task<BoundParameters> BindAsync(ProcedureDefinition definition, ApiCall call, int maximum, CancellationToken ct)
    {
        var request = call.Http.Request;
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        JsonElement? body = null;
        var fields = new Dictionary<string, StringValues>(StringComparer.OrdinalIgnoreCase);
        if (definition.Method == ProcedureMethod.Post)
        {
            if (request.ContentLength > maximum) throw new BadHttpRequestException("Request too large.", 413);
            var stream = request.Body is LimitedStream ? request.Body : new LimitedStream(request.Body, maximum);
            var expectsBody = definition.Parameters.Any(p => p.Source == ParameterSource.Body);
            MediaTypeHeaderValue.TryParse(request.ContentType, out var contentType);
            var type = contentType?.MediaType.Value?.ToLowerInvariant();
            if (type == "application/json")
            {
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                if (document.RootElement.ValueKind != JsonValueKind.Object) throw new ProcedureBindingException("", "Send a JSON object.");
                body = document.RootElement.Clone();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var property in body.Value.EnumerateObject())
                {
                    if (!seen.Add(property.Name)) throw new ProcedureBindingException(property.Name, "Send each value once.");
                    if (definition.Parameters.Any(p => p.Source == ParameterSource.Body && p.Name.Equals(property.Name, StringComparison.OrdinalIgnoreCase)))
                        values[property.Name] = definition.Location == ProcedureLocation.Database ? DatabaseValue(property.Value) : property.Value;
                }
                foreach (var p in definition.Parameters.Where(p => ProcedureValidator.Body(p.Name))) values[p.Name] = body.Value.GetRawText();
            }
            else if (request.HasFormContentType && call.Http.Features.Get<IFormFeature>()?.Form is { } parsed)
            {
                if (parsed.Files.Count != 0) throw new ProcedureBindingException("", "Send form fields without files.");
                foreach (var field in parsed) fields[field.Key] = field.Value;
            }
            else if (type == "application/x-www-form-urlencoded")
                fields = await new FormReader(stream).ReadFormAsync(ct);
            else if (type == "multipart/form-data")
            {
                var boundary = HeaderUtilities.RemoveQuotes(contentType!.Boundary).Value;
                if (string.IsNullOrEmpty(boundary) || boundary.Length > 128) throw new ProcedureBindingException("", "Invalid multipart boundary.");
                var reader = new MultipartReader(boundary, stream);
                while (await reader.ReadNextSectionAsync(ct) is { } part)
                {
                    if (!ContentDispositionHeaderValue.TryParse(part.ContentDisposition, out var disposition)
                        || !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase)
                        || disposition.FileName.HasValue || disposition.FileNameStar.HasValue
                        || HeaderUtilities.RemoveQuotes(disposition.Name).Value is not { Length: > 0 } name)
                        throw new ProcedureBindingException("", "Send form fields without files.");
                    using var text = new StreamReader(part.Body, Encoding.UTF8, leaveOpen: true);
                    fields[name] = StringValues.Concat(fields.GetValueOrDefault(name), await text.ReadToEndAsync(ct));
                }
            }
            else if (expectsBody || await stream.ReadAsync(new byte[1], ct) > 0)
                throw new BadHttpRequestException("Unsupported media type.", 415);
            if (!body.HasValue && definition.Parameters.Any(p => ProcedureValidator.Body(p.Name)))
                throw new BadHttpRequestException("ab_body requires JSON.", 415);
        }
        foreach (var p in definition.Parameters)
        {
            if (p.Source == ParameterSource.Path && call.RouteValues.TryGetValue(p.Name, out var path)) values[p.Name] = path;
            else if ((p.Source == ParameterSource.Query && request.Query.TryGetValue(p.Name, out var field))
                || (p.Source == ParameterSource.Body && fields.TryGetValue(p.Name, out field)))
            {
                if (field.Count > 1 && definition.Location != ProcedureLocation.CSharp)
                    throw new ProcedureBindingException(p.Name, "Send one value.");
                values[p.Name] = field.Count == 1 && !p.Kind.EndsWith("[]", StringComparison.Ordinal) && !p.Kind.StartsWith("IReadOnlyList", StringComparison.Ordinal)
                    ? field[0] : field.ToArray();
            }
        }
        return new(values, body);
    }

    internal static object? DatabaseValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null, JsonValueKind.String => value.GetString(), JsonValueKind.True => true,
        JsonValueKind.False => false, JsonValueKind.Number when value.TryGetDecimal(out var number) => number,
        _ => value.GetRawText(),
    };

    // Count actual bytes even when the request is chunked. Never change the host's form limits.
    private sealed class LimitedStream(Stream source, int maximum) : Stream
    {
        private long remaining = maximum;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await source.ReadAsync(buffer[..(int)Math.Min(buffer.Length, remaining + 1)], cancellationToken);
            if ((remaining -= count) < 0) throw new BadHttpRequestException("Request too large.", 413);
            return count;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
