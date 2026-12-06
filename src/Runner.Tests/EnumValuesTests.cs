using NUnit.Framework;

namespace LiveTests.Runner.Tests;

public class EnumValuesTests
{
    private enum Quality { Awful, Poor, Good }

    [Test]
    public void EnumTypeSeesThroughNullable()
    {
        Assert.That(EnumValues.EnumType(typeof(Quality)), Is.EqualTo(typeof(Quality)));
        Assert.That(EnumValues.EnumType(typeof(Quality?)), Is.EqualTo(typeof(Quality)));
        Assert.That(EnumValues.EnumType(typeof(int?)), Is.Null);
        Assert.That(EnumValues.EnumType(typeof(string)), Is.Null);
    }

    [Test]
    public void MemberIsFoundByName()
    {
        Assert.That(EnumValues.Member(typeof(Quality), "Good"), Is.EqualTo(Quality.Good));
    }

    [TestCase("Excellent")]
    [TestCase("good")]
    [TestCase("7")]
    [TestCase("1")]
    [TestCase(null)]
    public void AnythingButADeclaredNameIsRefused(string? name)
    {
        var error = Assert.Throws<InvalidOperationException>(() => EnumValues.Member(typeof(Quality), name));
        Assert.That(error!.Message, Does.EndWith("it has: Awful, Poor, Good"));
    }
}
