using System.Xml.Linq;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class ObjectMetricsTests
    {
        private static readonly Guid ObjectId = new("aaaa1111-2222-3333-4444-555566667777");

        [Fact]
        public async Task ObjectMetricCapabilitiesSendTheViewerBodiesAndParseTheirAnswers()
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri>
            {
                ["GetObjectCost"] = new("https://example.invalid/object-cost"),
                ["GetObjectPhysicsData"] = new("https://example.invalid/object-physics"),
                ["ResourceCostSelected"] = new("https://example.invalid/selection-cost"),
            });
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType!.MediaType);
                var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content.ReadAsStringAsync(ct))));
                switch (request.RequestUri!.AbsolutePath)
                {
                    case "/object-cost":
                        AssertObjectIds(body, "object_ids");
                        return GridFixture.Ok(
                            "<llsd><map><key>" + ObjectId.ToString("D") + "</key><map>" +
                            "<key>resource_cost</key><real>1.5</real>" +
                            "<key>linked_set_resource_cost</key><real>2.5</real>" +
                            "<key>physics_cost</key><real>0.5</real>" +
                            "<key>linked_set_physics_cost</key><real>3</real>" +
                            "</map></map></llsd>");
                    case "/object-physics":
                        AssertObjectIds(body, "object_ids");
                        return GridFixture.Ok(
                            "<llsd><map><key>" + ObjectId.ToString("D") + "</key><map>" +
                            "<key>PhysicsShapeType</key><integer>1</integer>" +
                            "<key>Density</key><real>1000</real>" +
                            "<key>Friction</key><real>0.6</real>" +
                            "<key>Restitution</key><real>0.5</real>" +
                            "<key>GravityMultiplier</key><real>1</real>" +
                            "</map></map></llsd>");
                    case "/selection-cost":
                        AssertObjectIds(body, "selected_roots");
                        return GridFixture.Ok(
                            "<llsd><map><key>selected</key><map>" +
                            "<key>physics</key><real>1</real>" +
                            "<key>streaming</key><real>2</real>" +
                            "<key>simulation</key><real>3</real>" +
                            "<key>prim_equiv</key><integer>7</integer>" +
                            "</map><key>transaction_id</key><undef /></map></llsd>");
                    default:
                        throw new Xunit.Sdk.XunitException("Unexpected capability " + request.RequestUri.AbsolutePath);
                }
            }));

            var costs = await http.GetObjectCostsAsync(grants, [ObjectId], token);
            var cost = Assert.Single(costs);
            Assert.Equal(ObjectId, cost.ObjectId);
            Assert.Equal(1.5, cost.ResourceCost);
            Assert.Equal(2.5, cost.LinkedSetResourceCost);
            Assert.Equal(0.5, cost.PhysicsCost);
            Assert.Equal(3, cost.LinkedSetPhysicsCost);

            var physics = await http.GetObjectPhysicsAsync(grants, ObjectId, token);
            var shape = physics;
            Assert.Equal(1, (int)shape.ShapeType);
            Assert.Equal(1000f, shape.Density);
            Assert.Equal(0.6f, shape.Friction!.Value, 0.001f);
            Assert.Equal(0.5f, shape.Restitution!.Value, 0.001f);
            Assert.Equal(1f, shape.GravityMultiplier!.Value, 0.001f);

            var selection = await http.GetSelectionCostAsync(grants, [ObjectId], true, token);
            Assert.Equal(1, selection.Physics);
            Assert.Equal(2, selection.Streaming);
            Assert.Equal(3, selection.Simulation);

            await Assert.ThrowsAsync<ArgumentException>(() => http.GetObjectCostsAsync(grants, [], token));
            await Assert.ThrowsAsync<ArgumentException>(() => http.GetSelectionCostAsync(grants, [], true, token));
        }

        [Fact]
        public async Task ObjectCostApplicationErrorsAndMissingRowsAreReportedPerId()
        {
            var token = TestContext.Current.CancellationToken;
            var missingId = new Guid("bbbb1111-2222-3333-4444-555566667777");
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["GetObjectCost"] = new("https://example.invalid/object-cost") });
            using var errorHttp = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok(
                "<llsd><map><key>error</key><map><key>identifier</key><string>TooManyObjects</string>" +
                "<key>message</key><string>too many</string></map></map></llsd>"))));
            var failed = await errorHttp.GetObjectCostResultsAsync(grants, [ObjectId, missingId], token);
            Assert.Equal(2, failed.Count);
            Assert.All(failed, row =>
            {
                Assert.False(row.Succeeded);
                Assert.Equal("TooManyObjects", row.ErrorIdentifier);
                Assert.Equal("too many", row.ErrorMessage);
            });
            Assert.Empty(await errorHttp.GetObjectCostsAsync(grants, [ObjectId], token));

            using var partialHttp = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok(
                "<llsd><map><key>" + ObjectId.ToString("D") + "</key><map>" +
                "<key>resource_cost</key><real>1</real><key>linked_set_resource_cost</key><real>2</real>" +
                "<key>physics_cost</key><real>3</real><key>linked_set_physics_cost</key><real>4</real>" +
                "</map></map></llsd>"))));
            var partial = await partialHttp.GetObjectCostResultsAsync(grants, [ObjectId, missingId], token);
            Assert.True(partial[0].Succeeded);
            Assert.Equal("ObjectCostDataMissing", partial[1].ErrorIdentifier);

            // The viewer reads each field with LLSD::asReal: strings parse and a missing field is 0, not a failed answer.
            using var lenientHttp = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok(
                "<llsd><map><key>" + ObjectId.ToString("D") + "</key><map>" +
                "<key>resource_cost</key><string>1.5</string><key>linked_set_resource_cost</key><integer>2</integer>" +
                "<key>physics_cost</key><undef /></map></map></llsd>"))));
            var lenient = Assert.Single(await lenientHttp.GetObjectCostResultsAsync(grants, [ObjectId], token));
            Assert.Equal(1.5f, lenient.Cost!.ResourceCost);
            Assert.Equal(2f, lenient.Cost.LinkedSetResourceCost);
            Assert.Equal(0f, lenient.Cost.PhysicsCost);
            Assert.Equal(0f, lenient.Cost.LinkedSetPhysicsCost);
        }

        [Fact]
        public async Task ObjectPhysicsRequestsAreBatchedAtTheViewerLimitAndReportMissingRows()
        {
            var token = TestContext.Current.CancellationToken;
            var ids = Enumerable.Range(0, 257).Select(index => new Guid(index + 1, 0, 0, new byte[8])).ToArray();
            var batches = new List<int>();
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["GetObjectPhysicsData"] = new("https://example.invalid/object-physics") });
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                var sent = Assert.IsType<LlsdXml.Array>(body.Entries["object_ids"]).Items;
                batches.Add(sent.Count);
                var entries = sent
                    .Select(item => Assert.IsType<LlsdXml.Scalar<Guid>>(item).Data)
                    .Where(id => id != ids[0])
                    .Select(id => "<key>" + id.ToString("D") + "</key><map><key>PhysicsShapeType</key><integer>2</integer></map>")
                    .ToArray();
                return GridFixture.Ok("<llsd><map>" + string.Concat(entries) + "</map></llsd>");
            }));

            var rows = await http.GetObjectPhysicsResultsAsync(grants, ids, token);
            Assert.Equal(new[] { 256, 1 }, batches);
            Assert.Equal(257, rows.Count);
            Assert.False(rows[0].Succeeded);
            Assert.Equal("PhysicsDataMissing", rows[0].ErrorIdentifier);
            Assert.All(rows.Skip(1), row =>
            {
                Assert.True(row.Succeeded);
                Assert.Equal((byte)2, row.Data!.ShapeType);
            });
        }

        [Fact]
        public async Task ObjectPhysicsApplicationErrorsFailEveryRequestedId()
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["GetObjectPhysicsData"] = new("https://example.invalid/object-physics") });
            using var http = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok(
                "<llsd><map><key>error</key><map><key>identifier</key><string>NoObject</string>" +
                "<key>message</key><string>missing</string></map></map></llsd>"))));
            var rows = await http.GetObjectPhysicsResultsAsync(grants, [ObjectId], token);
            var row = Assert.Single(rows);
            Assert.False(row.Succeeded);
            Assert.Equal("NoObject", row.ErrorIdentifier);
            Assert.Equal("missing", row.ErrorMessage);
            var error = await Assert.ThrowsAsync<GridException>(() => http.GetObjectPhysicsAsync(grants, ObjectId, token));
            Assert.Equal(GridErrorCode.ObjectPhysicsRequestRejected, error.Code);
        }

        private static void AssertObjectIds(LlsdXml.Map body, string key)
        {
            var ids = Assert.IsType<LlsdXml.Array>(body.Entries[key]);
            var id = Assert.IsType<LlsdXml.Scalar<Guid>>(Assert.Single(ids.Items));
            Assert.Equal(ObjectId, id.Data);
        }
    }
}
