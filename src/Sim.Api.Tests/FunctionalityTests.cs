using System.Diagnostics;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Sim.Api.Tests;

/// <summary>
/// Tests for core simulator features that had no coverage before.
/// </summary>
[TestClass]
public class FunctionalityTests : SimulationTestBase
{
    [TestInitialize]
    public void Init()
    {
        base.SetUp();
    }

    /// <summary>
    /// Posts an entry with an explicit tape value (the default helper uses the base tape).
    /// </summary>
    private async Task<HttpResponseMessage> PostEntryWithTape(string route, string tape)
    {
        var model = new
        {
            route,
            method = "GET",
            persistence = SimulationsDataEntryModel.PersistenceAlways,
            responseStatusCode = SimulationsDataEntryModel.ResponseOK200,
            responseBody = "ok",
            responseContentType = "text/plain",
            bodyRegex = "",
            tape
        };

        return await SimulatorClient.PostAsync("/api/simulations",
            new StringContent(System.Text.Json.JsonSerializer.Serialize(model), Encoding.UTF8,
                "application/json"));
    }

    [TestMethod]
    public async Task DeleteSingleEntry_RemovesOnlyThatEntry()
    {
        var add1 = await AddSimulatorEntry(new SimulationsDataEntryModel("/del/a", "GET",
            SimulationsDataEntryModel.PersistenceAlways, SimulationsDataEntryModel.ResponseOK200, "A",
            responseContentType: "text/plain"));
        var add2 = await AddSimulatorEntry(new SimulationsDataEntryModel("/del/b", "GET",
            SimulationsDataEntryModel.PersistenceAlways, SimulationsDataEntryModel.ResponseOK200, "B",
            responseContentType: "text/plain"));
        Assert.AreEqual(200, (int)add1.StatusCode);
        Assert.AreEqual(200, (int)add2.StatusCode);

        var id = (await add1.Content.ReadAsStringAsync()).Trim('"');
        var delete = await SimulatorClient.DeleteAsync($"/api/simulations?id={id}");
        Assert.AreEqual(200, (int)delete.StatusCode);

        var deleted = await SimulatorClient.GetAsync("/del/a");
        Assert.AreEqual(404, (int)deleted.StatusCode, "The deleted entry must be gone");

        var remaining = await SimulatorClient.GetAsync("/del/b");
        Assert.AreEqual(200, (int)remaining.StatusCode, "The other entry must stay");
    }

    [TestMethod]
    public async Task Purge_WithTape_OnlyDeletesThatTape()
    {
        base.SetUp(false); // no tape header on the client

        var add1 = await PostEntryWithTape("/taped/1", "tapeX");
        var add2 = await PostEntryWithTape("/taped/2", "tapeX");
        var add3 = await AddSimulatorEntry(new SimulationsDataEntryModel("/free", "GET",
            SimulationsDataEntryModel.PersistenceAlways, SimulationsDataEntryModel.ResponseOK200, "free",
            responseContentType: "text/plain"));
        Assert.AreEqual(200, (int)add1.StatusCode);
        Assert.AreEqual(200, (int)add2.StatusCode);
        Assert.AreEqual(200, (int)add3.StatusCode);

        var purge = await SimulatorClient.DeleteAsync("/api/simulations/purge?tape=tapeX");
        Assert.AreEqual(200, (int)purge.StatusCode);

        var list = await SimulatorClient.GetStringAsync("/api/simulations");
        Assert.IsFalse(list.Contains("/taped/1"), "The purged tape entry must be deleted");
        Assert.IsFalse(list.Contains("/taped/2"), "The purged tape entry must be deleted");
        Assert.IsTrue(list.Contains("/free"), "The entry without this tape must stay");

        var freeResponse = await SimulatorClient.GetAsync("/free");
        Assert.AreEqual(200, (int)freeResponse.StatusCode, "The entry without this tape must still answer");
    }

    [TestMethod]
    public async Task MethodMatching_EntryForPostIsNotReturnedForGet()
    {
        await AddSimulatorEntry(new SimulationsDataEntryModel("/method/test", "POST",
            SimulationsDataEntryModel.PersistenceAlways, SimulationsDataEntryModel.ResponseOK200, "post ok",
            responseContentType: "text/plain"));

        var get = await SimulatorClient.GetAsync("/method/test");
        Assert.AreEqual(404, (int)get.StatusCode,
            "An entry registered for POST must not answer a GET request");

        var post = await SimulatorClient.PostAsync("/method/test", new StringContent(""));
        Assert.AreEqual(200, (int)post.StatusCode, "The POST request must match the POST entry");
        var content = await post.Content.ReadAsStringAsync();
        Assert.AreEqual("post ok", content);
    }

    [TestMethod]
    public async Task PersistenceAlways_NeverExpires()
    {
        await AddSimulatorEntry(new SimulationsDataEntryModel("/always", "GET",
            SimulationsDataEntryModel.PersistenceAlways, SimulationsDataEntryModel.ResponseOK200, "always",
            responseContentType: "text/plain"));

        for (var i = 0; i < 5; i++)
        {
            var response = await SimulatorClient.GetAsync("/always");
            Assert.AreEqual(200, (int)response.StatusCode,
                $"Call {i + 1}: an entry with Persistence=Always must never expire");
        }
    }

    [TestMethod]
    public async Task TapeIsolation_AndUnknownTape()
    {
        base.SetUp(false); // no default tape header on the client

        await PostEntryWithTape("/isolated", "real-tape");

        // A request without a tape must not see an entry that has a tape.
        var withoutTape = await SimulatorClient.GetAsync("/isolated");
        Assert.AreEqual(404, (int)withoutTape.StatusCode,
            "An entry with a tape must not be returned for a request without a tape");

        // A request with an unknown tape must get "Out of tape".
        var request = new HttpRequestMessage(HttpMethod.Get, "/isolated");
        request.Headers.Add(SimulationsDataEntryModel.TapeHeader, "unknown-tape");
        var unknownTape = await SimulatorClient.SendAsync(request);
        Assert.AreEqual(400, (int)unknownTape.StatusCode, "400 is expected for an unknown tape");
        var content = await unknownTape.Content.ReadAsStringAsync();
        Assert.Contains("Out of tape", content);

        // A request with the correct tape must match.
        var correctRequest = new HttpRequestMessage(HttpMethod.Get, "/isolated");
        correctRequest.Headers.Add(SimulationsDataEntryModel.TapeHeader, "real-tape");
        var correct = await SimulatorClient.SendAsync(correctRequest);
        Assert.AreEqual(200, (int)correct.StatusCode, "The correct tape must match the entry");
    }

    [TestMethod]
    public async Task QueryParameterValue_MatchesIgnoreCasing()
    {
        await AddSimulatorEntry(new SimulationsDataEntryModel("/qcase?Key=ABC", "GET",
            SimulationsDataEntryModel.PersistenceAlways, SimulationsDataEntryModel.ResponseOK200, "case ok",
            responseContentType: "text/plain"));

        var response = await SimulatorClient.GetAsync("/qcase?key=abc");

        Assert.AreEqual(200, (int)response.StatusCode,
            "Query parameter matching must ignore casing for both key and value");
        var content = await response.Content.ReadAsStringAsync();
        Assert.AreEqual("case ok", content);
    }

    [TestMethod]
    public async Task TimeoutZero_AnswersImmediately()
    {
        await AddSimulatorEntry(new SimulationsDataEntryModel("/fast", "GET",
            SimulationsDataEntryModel.PersistenceAlways, SimulationsDataEntryModel.ResponseOK200, "fast",
            responseContentType: "text/plain", timeoutInMs: 0));

        var timer = Stopwatch.StartNew();
        var response = await SimulatorClient.GetAsync("/fast");
        timer.Stop();

        Assert.AreEqual(200, (int)response.StatusCode);
        Assert.IsTrue(timer.Elapsed < TimeSpan.FromSeconds(2),
            $"A timeout of 0 must not add a delay. The request took {timer.Elapsed.TotalSeconds}s");
    }

    [TestMethod]
    public async Task GetSimulations_ReturnsStoredEntries()
    {
        await AddSimulatorEntry(new SimulationsDataEntryModel("/listed", "GET",
            SimulationsDataEntryModel.PersistenceAlways, SimulationsDataEntryModel.ResponseOK200, "listed",
            responseContentType: "text/plain"));

        var response = await SimulatorClient.GetAsync("/api/simulations");

        Assert.AreEqual(200, (int)response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        Assert.Contains("/listed", json, "The list endpoint must return the stored entries");
    }
}
