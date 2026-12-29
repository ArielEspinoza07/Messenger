using System.Reflection;
using System.Reflection.Emit;

using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Locking;
using ArielEspinoza.Messenger.Tests.Support;

using Microsoft.Extensions.DependencyInjection;

namespace ArielEspinoza.Messenger.Tests;

[WithoutOverlapping(Key = nameof(CustomerId), LockFor = "00:30:00", DelayWhenLocked = "00:00:05")]
public sealed record DeclaredSync(string CustomerId);

[AsMessage("tests.report")]
[WithoutOverlapping(WhenLocked = WhenLocked.Discard)]
public sealed record DeclaredReport;

public sealed class WithoutOverlappingAttributeTests
{
    private static readonly Assembly Messages = typeof(DeclaredSync).Assembly;

    private static IReadOnlyDictionary<Type, OverlapRule> Overlapping(Action<MessengerBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddMessenger(m => configure(m.AddInMemoryTransport()));
        return services.BuildServiceProvider().GetRequiredService<MessengerConfiguration>().Overlapping;
    }

    private static AssemblyBuilder AssemblyWith(TypeAttributes type, params (string Name, object? Value)[] properties) =>
        DynamicMessages.AssemblyWith("Wrong", type, DynamicMessages.Attribute<WithoutOverlappingAttribute>([], properties));

    [Fact]
    public void AKeyedMessage_IsLockedByThePropertyItNames_WithItsDurations()
    {
        var rule = Overlapping(m => m.AddMessagesFromAssemblies(Messages))[typeof(DeclaredSync)];

        Assert.Equal($"{typeof(DeclaredSync).FullName}:42", rule.LockKey(new DeclaredSync("42")));
        Assert.Equal(TimeSpan.FromMinutes(30), rule.LockFor);
        Assert.Equal(WhenLocked.Delay, rule.WhenLocked);
        Assert.Equal(TimeSpan.FromSeconds(5), rule.DelayWhenLocked);
    }

    [Fact]
    public void AMessageWithoutAKey_IsLockedByItsAlias_WithTheDefaultDurations()
    {
        var rule = Overlapping(m => m.AddMessagesFromAssemblies(Messages))[typeof(DeclaredReport)];

        Assert.Equal("tests.report", rule.LockKey(new DeclaredReport()));
        Assert.Equal(WhenLocked.Discard, rule.WhenLocked);
        Assert.Equal(TimeSpan.FromHours(1), rule.LockFor);
        Assert.Equal(TimeSpan.FromSeconds(10), rule.DelayWhenLocked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADeclarationInCode_ReplacesTheAttribute_InAnyOrder(bool codeFirst)
    {
        static void Code(MessengerBuilder m) => m.WithoutOverlapping<DeclaredSync>(s => $"eu:{s.CustomerId}", o => o.LockFor = TimeSpan.FromHours(2));

        var rule = Overlapping(m =>
        {
            if (codeFirst)
                Code(m);
            m.AddMessagesFromAssemblies(Messages);
            if (!codeFirst)
                Code(m);
        })[typeof(DeclaredSync)];

        Assert.Equal($"{typeof(DeclaredSync).FullName}:eu:42", rule.LockKey(new DeclaredSync("42")));
        Assert.Equal(TimeSpan.FromHours(2), rule.LockFor);
        Assert.Equal(TimeSpan.FromSeconds(10), rule.DelayWhenLocked);
    }

    [Theory]
    [InlineData("Key", "CustomerId", "[WithoutOverlapping] on 'Wrong' has the key 'CustomerId', which is not a public property of the message.")]
    [InlineData("LockFor", "30", "[WithoutOverlapping] on 'Wrong' has the LockFor '30', which is not a duration")]
    [InlineData("DelayWhenLocked", "soon", "[WithoutOverlapping] on 'Wrong' has the DelayWhenLocked 'soon', which is not a duration")]
    [InlineData("LockFor", "00:00:00", "[WithoutOverlapping] on 'Wrong' has an invalid value.")]
    [InlineData("WhenLocked", (WhenLocked)7, "[WithoutOverlapping] on 'Wrong' has an invalid value.")]
    public void AWrongDeclaration_Throws(string property, object value, string message)
    {
        var assembly = AssemblyWith(TypeAttributes.Public | TypeAttributes.Sealed, (property, value));

        var exception = Assert.Throws<InvalidOperationException>(() => Overlapping(m => m.AddMessagesFromAssemblies(assembly)));

        Assert.StartsWith(message, exception.Message);
    }

    [Fact]
    public void ADeclarationOnAnAbstractClass_Throws()
    {
        var assembly = AssemblyWith(TypeAttributes.Public | TypeAttributes.Abstract);

        var exception = Assert.Throws<InvalidOperationException>(() => Overlapping(m => m.AddMessagesFromAssemblies(assembly)));

        Assert.StartsWith("[WithoutOverlapping] on 'Wrong' has no effect: an abstract class is never handled", exception.Message);
    }
}