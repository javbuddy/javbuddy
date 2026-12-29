using Javbuddy.Services.Api;
using Microsoft.OpenApi;

namespace Javbuddy.Startup.Api;

/// <summary>The multipart/form-data body a route takes besides (or instead of) JSON: its files and its text fields.
/// Declared once with <see cref="ApiFormBodyExtensions.WithFormBody"/>, it is both what the reference documents and
/// what <see cref="ReadAsync"/> holds a form to.</summary>
/// <param name="FileField">The documented name of the file part. A file is taken under any name but a text field's.</param>
/// <param name="ManyFiles">Whether the route takes several files under that name.</param>
/// <param name="TextFields">The text fields, all optional, with their schema type.</param>
public sealed record ApiFormBody(string FileField, bool ManyFiles, IReadOnlyDictionary<string, JsonSchemaType> TextFields)
{
    public const string ContentType = "multipart/form-data";

    /// <summary>The longest field name an error repeats in full: one may be as long as its part's headers (16 KB), in
    /// each of the form's parts.</summary>
    public const int MaxNamedLength = 100;

    /// <summary>The request's form, or the problem with it: a 400 for a malformed form or one with a field the route
    /// doesn't declare, <paramref name="tooLarge"/> when the body is over the route's size limit, or
    /// <paramref name="tooMany"/> when it has more parts than the route's form options allow. A field can come after the
    /// files, so the form is read to its end first; ASP.NET buffers the files on disk and deletes them with the
    /// response, refused or not.</summary>
    public static async Task<(IFormCollection? Form, IResult? Problem)> ReadAsync(HttpContext http, Func<IResult> tooLarge, CancellationToken ct, Func<IResult>? tooMany = null)
    {
        var body = http.GetEndpoint()?.Metadata.GetMetadata<ApiFormBody>()
            ?? throw new InvalidOperationException($"The route reads a form without declaring it with {nameof(ApiFormBodyExtensions.WithFormBody)}.");
        IFormCollection form;
        try
        {
            form = await http.Request.ReadFormAsync(ct);
        }
        catch (InvalidDataException ex) when (tooMany is not null && ex.Message.Contains("value count limit", StringComparison.OrdinalIgnoreCase))
        {
            return (null, tooMany());
        }
        catch (InvalidDataException ex)
        {
            return (null, ApiError.Invalid("", $"The form couldn't be read: {ex.Message}").ToProblem());
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return (null, tooLarge());
        }
        // The multipart reader has no type of its own for a form that ends early, before or within its closing boundary. Any
        // other I/O error isn't the form's: a full disk, a lost connection.
        catch (IOException ex) when (ex.Message.StartsWith("Unexpected end of Stream", StringComparison.OrdinalIgnoreCase)
            || ex.Message.StartsWith("Unexpected data found on the boundary line", StringComparison.OrdinalIgnoreCase))
        {
            return (null, ApiError.Invalid("", "The form couldn't be read: it is cut off or malformed.").ToProblem());
        }
        var errors = body.FindErrors(form);
        return errors.Count == 0 ? (form, null) : (null, ApiError.Invalid(errors).ToProblem());
    }

    /// <summary>Every part the route wouldn't use, by its name as sent (cut off after
    /// <see cref="MaxNamedLength"/> characters): a text field it doesn't have, a file sent as a text field, and text sent
    /// as the file. Names match in any case, as a JSON body's do. A part whose Content-Disposition isn't form-data can't
    /// be among them: ASP.NET leaves it out of the form.</summary>
    public Dictionary<string, string[]> FindErrors(IFormCollection form)
    {
        var errors = new Dictionary<string, string[]>();
        foreach (var (name, value) in form)
        {
            if (IsTextField(name))
            {
                continue;
            }
            if (!string.Equals(name, FileField, StringComparison.OrdinalIgnoreCase))
            {
                errors[name.Length > MaxNamedLength ? $"{name[..MaxNamedLength]}…" : name] = [UnknownField];
            }
            // A browser sends a file input nobody filled in as an empty value.
            else if (!string.IsNullOrEmpty(value.ToString()))
            {
                errors[name] = [$"{FileField} must be a file, not text."];
            }
        }
        foreach (var file in form.Files.Where(file => IsTextField(file.Name)))
        {
            errors[file.Name] = [$"{file.Name} must be text, not a file."];
        }
        return errors;
    }

    private bool IsTextField(string name) => TextFields.Keys.Contains(name, StringComparer.OrdinalIgnoreCase);

    private string UnknownField => TextFields.Count == 0
        ? $"Unknown field. The only field is {FileField}."
        : $"Unknown field. The fields are {string.Join(", ", TextFields.Keys.Prepend(FileField))}.";

    public OpenApiSchema ToSchema()
    {
        var file = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" };
        var properties = new Dictionary<string, IOpenApiSchema>
        {
            [FileField] = ManyFiles ? new OpenApiSchema { Type = JsonSchemaType.Array, Items = file } : file,
        };
        foreach (var (name, type) in TextFields)
        {
            properties[name] = new OpenApiSchema { Type = type, Format = type == JsonSchemaType.Integer ? "int32" : null };
        }
        return new() { Type = JsonSchemaType.Object, Properties = properties, Required = new HashSet<string> { FileField }, AdditionalPropertiesAllowed = false };
    }
}

public static class ApiFormBodyExtensions
{
    /// <summary>Declares the form a route reads with <see cref="ApiFormBody.ReadAsync"/>, and documents it: the route
    /// reads the form itself, so the OpenAPI generator only knows the JSON body's type. The route's <c>Accepts</c> has to
    /// name <see cref="ApiFormBody.ContentType"/> too.</summary>
    public static RouteHandlerBuilder WithFormBody(this RouteHandlerBuilder route, ApiFormBody body) =>
        route.WithMetadata(body).AddOpenApiOperationTransformer((operation, _, _) =>
        {
            if (operation.RequestBody?.Content is { } content && content.ContainsKey(ApiFormBody.ContentType))
            {
                content[ApiFormBody.ContentType] = new OpenApiMediaType { Schema = body.ToSchema() };
            }
            return Task.CompletedTask;
        });
}
