using NaughtyCommits.Models;
using Xunit;

namespace NaughtyCommits.Tests;

public sealed class SettingsTests
{
    [Theory]
    [InlineData("openrouter/free")]
    [InlineData("provider/model:free")]
    public void Free_models_are_accepted(string model) =>
        Assert.Equal(model, new AuditSettings(AiModel: model).AiModel);

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("paid/model")]
    [InlineData(":free")]
    [InlineData("https://custom.example")]
    [InlineData("provider/model:FREE")]
    [InlineData("provider/ model:free")]
    public void Paid_or_invalid_models_are_rejected_on_constructor_and_init(string model)
    {
        Assert.Throws<ArgumentException>(() => new AuditSettings(AiModel: model));
        Assert.Throws<ArgumentException>(() => new AuditSettings() with { AiModel = model });
    }
}
