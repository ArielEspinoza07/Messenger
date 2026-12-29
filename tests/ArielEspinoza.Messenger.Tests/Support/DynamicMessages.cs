using System.Reflection;
using System.Reflection.Emit;

namespace ArielEspinoza.Messenger.Tests.Support;

// Message types in an assembly of their own, so a type declared wrongly does not break the tests that scan this one.
public static class DynamicMessages
{
    public static AssemblyBuilder AssemblyWith(string typeName, TypeAttributes attributes, params CustomAttributeBuilder[] declarations)
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName($"Messages{Guid.NewGuid():N}"), AssemblyBuilderAccess.Run);
        var type = assembly.DefineDynamicModule("Messages").DefineType(typeName, attributes);
        foreach (var declaration in declarations)
            type.SetCustomAttribute(declaration);

        type.CreateType();
        return assembly;
    }

    // An attribute built with the constructor that takes the arguments, and the given properties set.
    public static CustomAttributeBuilder Attribute<TAttribute>(object[] arguments, params (string Name, object? Value)[] properties)
        where TAttribute : Attribute
    {
        var constructor = typeof(TAttribute).GetConstructor([.. arguments.Select(a => a.GetType())])!;
        return new CustomAttributeBuilder(
            constructor,
            arguments,
            [.. properties.Select(p => typeof(TAttribute).GetProperty(p.Name)!)],
            [.. properties.Select(p => p.Value)]);
    }
}