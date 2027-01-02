using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Javbuddy.Services.Api;
using Javbuddy.Services.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Scalar.AspNetCore;

namespace Javbuddy.Startup;

/// <summary>The API's OpenAPI document (<c>/api/v1/openapi.json</c>) and its Scalar reference UI
/// (<c>/api/docs</c>). Both are anonymous, since a browser can't send a header on a plain page load: they describe the
/// API, never data, and every call made from Scalar still needs the key. Mapped only when a key is configured.</summary>
public static class ApiDocsEndpoints
{
    public const string ApiKeySecurityScheme = "ApiKey";
    public const string BearerSecurityScheme = "Bearer";
    private const string OpenApiRoutePattern = "/api/{documentName}/openapi.json";

    public static IServiceCollection AddApiDocs(this IServiceCollection services) =>
        services.AddOpenApi(ApiEndpoints.DocumentName, options =>
        {
            // Only the API: the app's media, DeoVR and download routes are minimal APIs too.
            options.ShouldInclude = description => description.RelativePath?.StartsWith(ApiEndpoints.Root[1..] + "/", StringComparison.Ordinal) == true;
            options.AddDocumentTransformer<ApiKeySecurityTransformer>();
            options.AddDocumentTransformer<ServerUrlTransformer>();
            options.AddDocumentTransformer<OpenResponseSchemasTransformer>();
            options.AddDocumentTransformer<PlainResponseNumbersTransformer>();
            options.AddDocumentTransformer<NotNullFieldsTransformer>();
            options.AddSchemaTransformer<ApiEnumSchemaTransformer>();
            options.AddSchemaTransformer<ProblemSchemaTransformer>();
            options.AddSchemaTransformer<InputLimitsTransformer>();
            options.AddOperationTransformer<RequiredInputTransformer>();
        });

    public static void MapApiDocsEndpoints(this WebApplication app)
    {
        app.MapOpenApi(OpenApiRoutePattern).AllowAnonymous();

        // "Try it" asks for the key and sends it as X-Api-Key. The configured key is never put in the page.
        app.MapScalarApiReference("/api/docs", options => options
                .WithTitle("Javbuddy API")
                .WithOpenApiRoutePattern(OpenApiRoutePattern)
                .AddPreferredSecuritySchemes(ApiKeySecurityScheme)
                .AddApiKeyAuthentication(ApiKeySecurityScheme, _ => { })
                // Nothing of Scalar's own service in a self-hosted app: no developer toolbar (it advertises deploying
                // on Scalar), no telemetry, and no AI chat or MCP integration (both Scalar cloud features).
                .HideDeveloperTools()
                .DisableTelemetry()
                .DisableAgent()
                .DisableMcp())
            .AllowAnonymous();
    }

    /// <summary>Sets the document's one server to the address the document was requested on, with the scheme and host a
    /// trusted reverse proxy forwarded (applied by the forwarded-headers middleware, see ForwardedHeadersSetup): with the
    /// proxy's http scheme a browser would block Scalar's calls to it as mixed content.</summary>
    private sealed class ServerUrlTransformer(IHttpContextAccessor httpContextAccessor) : IOpenApiDocumentTransformer
    {
        public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
        {
            if (httpContextAccessor.HttpContext?.Request is { } request)
            {
                document.Servers = [new OpenApiServer { Url = RequestBaseUrl.From(request) }];
            }
            return Task.CompletedTask;
        }
    }

    /// <summary>Declares the API key, as the X-Api-Key header or as an HTTP bearer token, and requires one of them on
    /// every operation (two requirements, so either satisfies it).</summary>
    private sealed class ApiKeySecurityTransformer : IOpenApiDocumentTransformer
    {
        public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
        {
            document.Info.Title = "Javbuddy API";
            document.Info.Version = ApiSystemOperations.Version;
            document.Info.Description = "A JSON body may hold only the fields its schema lists: any other field, at any depth, is a 400 naming it, and nothing is changed. The same goes for the text fields of a multipart/form-data upload. A response can gain fields in a later version, so ignore the ones you don't know.\n\n"
                + "A parameter or field with a fixed set of values lists them, and one with a limit or a default says so. In the query string a listed value is taken in any casing; in a body, send it exactly as listed. A later version can add values and raise limits.\n\n"
                + "An address in a response that starts with / (webUrl, streamUrl, thumbUrl, ...) is relative to the root of this server: put its scheme and host in front. The others are full addresses outside Javbuddy: jellyfinUrl, an integration's url, and the pictures and trailers of a lookup, of /catalog and actors' missing releases, and of /discover.";

            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes[ApiKeySecurityScheme] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = ApiKeyAuthentication.HeaderName,
                Description = "The key set in Api__Key.",
            };
            document.Components.SecuritySchemes[BearerSecurityScheme] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                Description = "The key set in Api__Key, as Authorization: Bearer <key>.",
            };

            foreach (var operation in Operations(document))
            {
                operation.Security ??= [];
                operation.Security.Add(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(ApiKeySecurityScheme, document)] = [] });
                operation.Security.Add(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(BearerSecurityScheme, document)] = [] });
            }
            return Task.CompletedTask;
        }
    }

    /// <summary>Leaves only the request bodies' schemas closed (<c>additionalProperties: false</c>). The generator closes
    /// every schema, because the API's JSON options refuse an unknown field, but only a body is read with them: a
    /// response may gain a field within /api/v1, and a client generated from a closed schema would refuse it.</summary>
    private sealed class OpenResponseSchemasTransformer : IOpenApiDocumentTransformer
    {
        public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
        {
            foreach (var schema in SchemasWithin(document, ResponseSchemas(document)))
            {
                schema.AdditionalPropertiesAllowed = true;
            }
            return Task.CompletedTask;
        }
    }

    /// <summary>Shows a number in a response, or in the body of a <c>PATCH</c>, as just that. The generator adds "or a
    /// string" (with a pattern) to every number, because the API's JSON options read <c>"5"</c> as 5. They never write
    /// one that way, though, and a <c>PATCH</c> route reads its body field by field, without them, and refuses a string.
    /// A schema that a bound body uses too keeps the string, which is true there.</summary>
    private sealed class PlainResponseNumbersTransformer : IOpenApiDocumentTransformer
    {
        public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
        {
            var bound = SchemasWithin(document, BodySchemas(document, method => method != HttpMethod.Patch));
            var plain = SchemasWithin(document, ResponseSchemas(document).Concat(BodySchemas(document, method => method == HttpMethod.Patch)));
            foreach (var schema in plain.Except(bound))
            {
                if (schema.Type is { } type && (type & (JsonSchemaType.Integer | JsonSchemaType.Number)) != 0 && type.HasFlag(JsonSchemaType.String))
                {
                    schema.Type = type & ~JsonSchemaType.String;
                    schema.Pattern = null;
                }
            }
            return Task.CompletedTask;
        }
    }

    private static IEnumerable<OpenApiOperation> Operations(OpenApiDocument document) =>
        document.Paths.Values.SelectMany(path => path.Operations?.Values ?? Enumerable.Empty<OpenApiOperation>());

    private static IEnumerable<IOpenApiSchema?> ResponseSchemas(OpenApiDocument document) =>
        Operations(document)
            .SelectMany(operation => operation.Responses?.Values ?? Enumerable.Empty<IOpenApiResponse>())
            .SelectMany(response => response.Content?.Values ?? Enumerable.Empty<IOpenApiMediaType>())
            .Select(content => content.Schema);

    private static IEnumerable<IOpenApiSchema?> BodySchemas(OpenApiDocument document, Func<HttpMethod, bool> ofMethod) =>
        document.Paths.Values.SelectMany(path => path.Operations ?? [])
            .Where(operation => ofMethod(operation.Key))
            .SelectMany(operation => operation.Value.RequestBody?.Content?.Values ?? Enumerable.Empty<IOpenApiMediaType>())
            .Select(content => content.Schema);

    /// <summary>The schemas and everything they hold, however deep: fields, items, dictionary values, alternatives, and
    /// the components they refer to.</summary>
    private static HashSet<OpenApiSchema> SchemasWithin(OpenApiDocument document, IEnumerable<IOpenApiSchema?> schemas)
    {
        var found = new HashSet<OpenApiSchema>(ReferenceEqualityComparer.Instance);
        foreach (var schema in schemas)
        {
            Add(schema);
        }
        return found;

        void Add(IOpenApiSchema? schema)
        {
            if (schema is OpenApiSchemaReference { Reference.Id: { } id } && document.Components?.Schemas?.TryGetValue(id, out var component) == true)
            {
                schema = component;
            }
            if (schema is not OpenApiSchema own || !found.Add(own))
            {
                return;
            }
            IEnumerable<IOpenApiSchema?> parts = [.. own.Properties?.Values ?? [], .. own.OneOf ?? [], .. own.AnyOf ?? [], .. own.AllOf ?? [], own.Items, own.AdditionalProperties];
            foreach (var part in parts)
            {
                Add(part);
            }
        }
    }

    /// <summary>Takes null out of the request fields marked <see cref="ApiNotNullAttribute"/>, which the generator shows
    /// as nullable because their C# type is. A document transformer, because a schema transformer sees the fields before
    /// the generator has settled their references, and an enum would lose its name.</summary>
    private sealed class NotNullFieldsTransformer : IOpenApiDocumentTransformer
    {
        public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
        {
            var bodies = context.DescriptionGroups.SelectMany(group => group.Items).SelectMany(api => api.ParameterDescriptions)
                .Where(input => input.Source == BindingSource.Body)
                .Select(input => input.Type)
                .Distinct();
            foreach (var type in bodies)
            {
                if (document.Components?.Schemas?.TryGetValue(type.Name, out var schema) != true || schema?.Properties is not { } fields)
                {
                    continue;
                }
                foreach (var parameter in type.GetConstructors().SelectMany(c => c.GetParameters()).Where(p => p.IsDefined(typeof(ApiNotNullAttribute), false)))
                {
                    var name = JsonNamingPolicy.CamelCase.ConvertName(parameter.Name!);
                    fields[name] = WithoutNull(fields[name]);
                }
            }
            return Task.CompletedTask;
        }
    }

    /// <summary>Marks what a problem response always holds: its <c>status</c>, and a validation problem's
    /// <c>errors</c>. The serializer leaves out the framework type's other members when they're null.</summary>
    private sealed class ProblemSchemaTransformer : IOpenApiSchemaTransformer
    {
        public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
        {
            if (context.JsonTypeInfo.Type.IsAssignableTo(typeof(ProblemDetails)) && schema.Properties is { } properties)
            {
                properties["status"] = WithoutNull(properties["status"]);
                schema.Required = new HashSet<string>(properties.Keys.Where(name => name is "status" or "errors"));
            }
            return Task.CompletedTask;
        }
    }

    /// <summary>Gives a query parameter or a request field the values, limits and default its
    /// <see cref="ApiValuesAttribute"/>, <see cref="ApiLimitsAttribute"/> and <see cref="ApiDefaultAttribute"/>
    /// name, and the date format of an <see cref="ApiDateAttribute"/>.</summary>
    private sealed class InputLimitsTransformer : IOpenApiSchemaTransformer
    {
        public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
        {
            // A request record's attributes are on its constructor's parameters.
            var input = context.JsonPropertyInfo is { } property
                ? property.AssociatedParameter?.AttributeProvider as ParameterInfo
                : (context.ParameterDescription?.ParameterDescriptor as IParameterInfoParameterDescriptor)?.ParameterInfo;
            if (input is null)
            {
                return Task.CompletedTask;
            }

            if (input.GetCustomAttribute<ApiValuesAttribute>() is { } values)
            {
                schema.Enum = [.. values.Values.Select(n => (JsonNode)JsonValue.Create(n))];
                if (context.JsonPropertyInfo is not null && schema.Type?.HasFlag(JsonSchemaType.Null) == true)
                {
                    // An enum without it would rule out the null the type allows.
                    schema.Enum.Add(JsonNullSentinel.JsonNull);
                }
            }
            if (input.GetCustomAttribute<ApiLimitsAttribute>() is { } limits)
            {
                int? min = limits.Min == int.MinValue ? null : limits.Min;
                int? max = limits.Max == int.MaxValue ? null : limits.Max;
                if (schema.Type?.HasFlag(JsonSchemaType.Array) == true)
                {
                    (schema.MinItems, schema.MaxItems) = (min, max);
                }
                else if (schema.Type?.HasFlag(JsonSchemaType.Integer) == true)
                {
                    (schema.Minimum, schema.Maximum) = (min?.ToString(CultureInfo.InvariantCulture), max?.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    schema.MaxLength = max;
                }
            }
            if (input.IsDefined(typeof(ApiDateAttribute), false))
            {
                schema.Format = "date";
            }
            if (input.GetCustomAttribute<ApiDefaultAttribute>() is { } fallback)
            {
                schema.Default = JsonSerializer.SerializeToNode(fallback.Value);
            }
            return Task.CompletedTask;
        }
    }

    /// <summary>Marks the query parameters and bodies a route can't do without as required: those marked
    /// <see cref="ApiNotNullAttribute"/>, and a body with a required field. The handlers take them as nullable, so the
    /// generator shows them as optional, and the body as possibly null.</summary>
    private sealed class RequiredInputTransformer : IOpenApiOperationTransformer
    {
        public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
        {
            foreach (var input in context.Description.ParameterDescriptions)
            {
                var marked = (input.ParameterDescriptor as IParameterInfoParameterDescriptor)?.ParameterInfo.IsDefined(typeof(ApiNotNullAttribute), false) == true;
                if (input.Source == BindingSource.Body)
                {
                    if (operation.RequestBody is OpenApiRequestBody { Content: { } content } body
                        && (marked || HasRequiredField(input.Type)))
                    {
                        body.Required = true;
                        foreach (var media in content.Values.OfType<OpenApiMediaType>())
                        {
                            media.Schema = media.Schema is { } schema ? WithoutNull(schema) : null;
                        }
                    }
                }
                else if (marked && operation.Parameters?.FirstOrDefault(p => p.Name == input.Name) is OpenApiParameter parameter)
                {
                    parameter.Required = true;
                }
            }
            return Task.CompletedTask;
        }

        /// <summary>As the generator decides it: a constructor parameter without a default value.</summary>
        private static bool HasRequiredField(Type type) =>
            type.GetConstructors() is [var constructor] && constructor.GetParameters().Any(p => !p.HasDefaultValue);
    }

    /// <summary>The schema without null as one of its types, or as one of the two alternatives of a nullable
    /// reference.</summary>
    private static IOpenApiSchema WithoutNull(IOpenApiSchema schema)
    {
        if (schema is OpenApiSchema own)
        {
            if (own.OneOf is { Count: 2 } either && either.FirstOrDefault(s => s.Type != JsonSchemaType.Null) is { } other && either.Any(s => s.Type == JsonSchemaType.Null))
            {
                return other;
            }
            own.Type &= ~JsonSchemaType.Null;
        }
        return schema;
    }

    /// <summary>Describes each API enum (one carrying <see cref="ApiEnumConverter{T}"/>) as a string schema with its
    /// wire names, under the enum's own name in the components: the converter isn't the built-in string-enum one, so the
    /// schema generator can't see the names, and leaves a nullable one or a list of them without a schema at all.</summary>
    private sealed class ApiEnumSchemaTransformer : IOpenApiSchemaTransformer
    {
        public async Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
        {
            var info = context.JsonTypeInfo;
            if (ApiEnumOf(info.Type) is { } enumType)
            {
                if (Nullable.GetUnderlyingType(info.Type) is null || context.Document is not { } document)
                {
                    schema.Type = JsonSchemaType.String;
                    schema.Enum = EnumValues(enumType);
                }
                else
                {
                    schema.Type = null;
                    schema.Enum = null;
                    schema.OneOf = [new OpenApiSchema { Type = JsonSchemaType.Null }, await ReferenceAsync(document, enumType, context, cancellationToken)];
                }
            }
            else if (info.Kind == JsonTypeInfoKind.Enumerable && info.ElementType is { } element && ApiEnumOf(element) is { } itemType)
            {
                schema.Items = context.Document is { } document
                    ? await ReferenceAsync(document, itemType, context, cancellationToken)
                    : new OpenApiSchema { Type = JsonSchemaType.String, Enum = EnumValues(itemType) };
            }
        }

        private static async Task<OpenApiSchemaReference> ReferenceAsync(
            OpenApiDocument document, Type enumType, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
        {
            if (document.Components?.Schemas?.ContainsKey(enumType.Name) != true)
            {
                // From the generator, for the description the enum's comment gives it.
                var described = await context.GetOrCreateSchemaAsync(enumType, cancellationToken: cancellationToken);
                document.AddComponent(enumType.Name, new OpenApiSchema { Type = JsonSchemaType.String, Enum = EnumValues(enumType), Description = described.Description });
            }
            return new OpenApiSchemaReference(enumType.Name, document);
        }

        private static Type? ApiEnumOf(Type type)
        {
            var enumType = Nullable.GetUnderlyingType(type) ?? type;
            return enumType.IsEnum && enumType.GetCustomAttribute<JsonConverterAttribute>()?.ConverterType == typeof(ApiEnumConverter<>).MakeGenericType(enumType)
                ? enumType
                : null;
        }

        private static List<JsonNode> EnumValues(Type enumType) =>
            [.. ApiEnum.Names(enumType).Select(n => (JsonNode)JsonValue.Create(n))];
    }
}
