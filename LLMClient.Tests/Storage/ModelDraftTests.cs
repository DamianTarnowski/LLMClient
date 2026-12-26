using LLMClient.Core.Models;
using LLMClient.Core.Persistence;
using NUnit.Framework;

namespace LLMClient.Tests.Storage;

[TestFixture]
public sealed class ModelDraftTests : StorageFixture
{
    [Test]
    public void BlankProfileExplainsWhichFieldIsMissing()
    {
        var edit = new ModelDraft();
        Assert.That(edit.Validate() is MissingField { Resource: "Name" }, Is.True);
        edit.Form.Name = "Notes";
        Assert.That(edit.Validate() is MissingField { Resource: "ModelId" }, Is.True);
        edit.Form.ModelId = "notes";
        Assert.That(edit.Validate() is MissingField { Resource: "ApiKey" }, Is.True);
        edit.Form.Provider = AiProvider.LocalModel;
        Assert.That(edit.Validate() is ProfileReady, Is.True);
    }

    [TestCase("missing-scheme")]
    [TestCase("file:///notes")]
    [TestCase("")]
    public void CustomEndpointRequiresAServiceAddress(string address)
    {
        var edit = new ModelDraft();
        edit.Form.Name = "Notes";
        edit.Form.ModelId = "notes";
        edit.Form.Provider = AiProvider.OpenAICompatible;
        edit.Form.Endpoint = address;
        Assert.That(edit.Validate() is BadAddress, Is.True);
    }

    [Test]
    public async Task EditDoesNotTouchTheOriginalOrCarryItsSettingToADifferentTarget()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, db => db.CreateTable<AiModel>());
        using var access = await store.AcquireAsync();
        var row = new AiModel { Name = "City", ModelId = "notes", Provider = AiProvider.OpenAICompatible,
            Endpoint = "https://example.invalid/chat" };
        await access.Connection.InsertAsync(row);
        var catalog = new ModelCatalog(store);
        var saved = (await catalog.ReadAsync(_ => Resolve(false))).Single();
        var edit = new ModelDraft(saved);
        Assert.That(edit.Form.ApiKey.Length, Is.Zero);
        edit.Form.Name = "Travel";
        Assert.That(saved.Name, Is.EqualTo("City"));
        Assert.That(edit.CanKeepSetting, Is.True);
        Assert.That(edit.Validate() is ProfileReady, Is.True);
        edit.Form.Endpoint = "https://example.invalid/another";
        Assert.That(edit.CanKeepSetting, Is.False);
        Assert.That(edit.Validate() is MissingField { Resource: "ApiKey" }, Is.True);
        edit.Form.ApiKey = TestKey;
        edit.Form.Provider = AiProvider.OpenAI;
        Assert.That(edit.Form.ApiKey.Length, Is.Zero);
        Assert.That(edit.CanKeepSetting, Is.False);
        Assert.That(edit.Validate() is MissingField { Resource: "ApiKey" }, Is.True);
        Assert.That(saved.Provider, Is.EqualTo(AiProvider.OpenAICompatible));
        Assert.That((await access.Connection.GetAsync<AiModel>(saved.Id)).Name, Is.EqualTo("City"));
    }
}
