using Javbuddy.Services.Api;
using Javbuddy.Services.Infrastructure;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>Reports a tool call that database maintenance kept from saving (<see cref="DatabaseMaintenanceException"/>) as a
/// tool error that says so, where the SDK would answer only "An error occurred invoking …".</summary>
public static class McpMaintenanceFilter
{
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Apply(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, ct) =>
        {
            try
            {
                return await next(context, ct);
            }
            catch (DatabaseMaintenanceException exception)
            {
                return McpToolResults.Error(ApiError.Unavailable(exception.Message));
            }
        };
}
