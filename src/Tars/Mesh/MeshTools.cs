using System.ComponentModel;
using Tars.Protocol;

namespace Tars.Mesh;

internal static class MeshTools
{
    private static MeshPipeBridge? _bridge;

    public static void Attach(MeshPipeBridge bridge) => _bridge = bridge;

    private static MeshPipeBridge Bridge =>
        _bridge ?? throw new InvalidOperationException("MeshPipeBridge nao inicializado.");

    [Description("Lista entidades no mesh (ids, aliases, visibilidade). Use antes de centralizar se o nome for ambiguo.")]
    public static Task<string> ListEntitiesAsync(CancellationToken cancellationToken = default) =>
        Bridge.ExecuteAsync(WireMeshAction.ListEntities, cancellationToken: cancellationToken);

    [Description("Centraliza uma entidade do mesh no centro da tela (ajusta o pan). Ids: agent/agente/bola, browser/navegador. Ex.: 'centralize o navegador'.")]
    public static Task<string> CenterEntityAsync(
        [Description("Id ou alias: browser, navegador, agent, agente, bola")] string name,
        CancellationToken cancellationToken = default) =>
        Bridge.ExecuteAsync(WireMeshAction.CenterEntity, text: name, cancellationToken: cancellationToken);
}
