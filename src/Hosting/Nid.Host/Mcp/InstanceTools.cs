using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Nid.Host.Api;

namespace Nid.Host.Mcp;

[McpServerToolType]
public sealed class InstanceTools
{
    /// <summary>#843: most clients do not show the handshake's server info to the model, so the version is a tool too.</summary>
    [McpServerTool(Name = "get_instance", ReadOnly = true)]
    [Description("The Nid version this instance runs, as GET /api/v1/platform/version answers it. A tool you expect but cannot find usually "
        + "means an instance older than the release that added it, or a client that loaded its tool list before the instance was updated "
        + "(a new conversation reloads it). " + McpSetup.Untrusted)]
    public static CallToolResult GetInstance(IServiceProvider services) => McpCalls.Answer(services, new VersionView(PlatformEndpoints.Version));
}
