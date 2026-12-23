using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Soenneker.Gdelt.Runners.OpenApiClient.Utils;

namespace Soenneker.Gdelt.Runners.OpenApiClient.Tests;

public sealed class GdeltOpenApiClientRunnerTests
{
    [Test]
    public async Task ParsesReferenceAndBlocksContractLoss()
    {
        var paths = new JsonObject();
        ReferenceSource.Add(paths, """
            https://api.gdeltproject.org/api/v2/sample/sample
            <ul><li><strong>QUERY.</strong></li><li><strong>MODE</strong></li>
            <li><strong>FORMAT</strong><ul><li><strong>CSV</strong></li></ul></li></ul>
            """);
        JsonObject spec = ReferenceSource.Build(paths);
        await Assert.That(paths["/api/v2/sample/sample"]!["get"]!["parameters"]!.AsArray().Count).IsEqualTo(3);
        ContractGuard.Validate(spec, null);
        JsonObject next = spec.DeepClone().AsObject();
        ContractGuard.Validate(next, spec);
        next["paths"] = new JsonObject { ["/other"] = JsonNode.Parse("""{"get":{"responses":{"200":{"description":"OK"}}}}""") };
        await Assert.That(() => ContractGuard.Validate(next, spec)).Throws<InvalidDataException>();
    }
}




