using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace EasyStyledProperty;

[Generator]
public class StyledPropertyGenerator : IIncrementalGenerator
{
    private const string AttributeSourceCode = @"#nullable enable
using System;

namespace EasyStyledProperty
{
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class StyledPropertyAttribute : Attribute
    {
        public string PropertyName { get; }
        public Type PropertyType { get; }
        public object? DefaultValue { get; }
        public bool BindsTwoWayByDefault { get; set; } = false;
        public string? CoerceCallback { get; set; }
        public string? PropertyChangedCallback { get; set; }
        
        public StyledPropertyAttribute(string propertyName, Type propertyType, object? defaultValue = null)
        {
            PropertyName = propertyName;
            PropertyType = propertyType;
            DefaultValue = defaultValue;
        }
    }
}";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // 首先生成特性类
        context.RegisterPostInitializationOutput(ctx => ctx.AddSource(
            "StyledPropertyAttribute.g.cs",
            SourceText.From(AttributeSourceCode, Encoding.UTF8)));

        // 过滤带有 StyledProperty 特性的类
        var provider = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: (s, _) => s is ClassDeclarationSyntax,
                transform: (ctx, _) => GetClassDeclarationForSourceGen(ctx))
            .Where(t => t.found)
            .Select((t, _) => t.classDeclaration);

        // 生成代码
        context.RegisterSourceOutput(
            context.CompilationProvider.Combine(provider.Collect()),
            (ctx, t) => GenerateCode(ctx, t.Left, t.Right));
    }

    private static (ClassDeclarationSyntax classDeclaration, bool found) GetClassDeclarationForSourceGen(
        GeneratorSyntaxContext context)
    {
        var classDeclarationSyntax = (ClassDeclarationSyntax)context.Node;

        // 检查类是否有任何特性
        foreach (var attributeListSyntax in classDeclarationSyntax.AttributeLists)
        {
            foreach (var attributeSyntax in attributeListSyntax.Attributes)
            {
                if (context.SemanticModel.GetSymbolInfo(attributeSyntax).Symbol is not IMethodSymbol attributeSymbol)
                    continue;

                var attributeName = attributeSymbol.ContainingType.ToDisplayString();

                // 检查是否是 StyledPropertyAttribute
                if (attributeName == "EasyStyledProperty.StyledPropertyAttribute")
                    return (classDeclarationSyntax, true);
            }
        }

        return (classDeclarationSyntax, false);
    }

    private void GenerateCode(SourceProductionContext context, Compilation compilation,
        ImmutableArray<ClassDeclarationSyntax> classDeclarations)
    {
        foreach (var classDeclarationSyntax in classDeclarations)
        {
            var semanticModel = compilation.GetSemanticModel(classDeclarationSyntax.SyntaxTree);

            if (semanticModel.GetDeclaredSymbol(classDeclarationSyntax) is not INamedTypeSymbol classSymbol)
                continue;

            var attributes = classSymbol.GetAttributes()
                .Where(a => a.AttributeClass?.Name == "StyledPropertyAttribute")
                .ToArray();

            if (!attributes.Any()) continue;

            var sourceBuilder = new StringBuilder();
            GenerateStyledProperties(sourceBuilder, classSymbol, attributes);

            var source = sourceBuilder.ToString();
            context.AddSource($"{classSymbol.Name}.StyledProperties.g.cs", SourceText.From(source, Encoding.UTF8));
        }
    }

    private void GenerateStyledProperties(StringBuilder sb, INamedTypeSymbol classSymbol, IEnumerable<AttributeData> attributes)
    {
        sb.AppendLine("using Avalonia;");
        sb.AppendLine("using System.Windows.Input;");
        sb.AppendLine("using Avalonia.Media;");
        sb.AppendLine("using FluentIcons.Common;");
        sb.AppendLine();
        sb.AppendLine($"namespace {classSymbol.ContainingNamespace};");
        sb.AppendLine();
        sb.AppendLine($"public partial class {classSymbol.Name}");
        sb.AppendLine("{");

        foreach (var attribute in attributes)
        {
            if (attribute.ConstructorArguments.Length < 2) continue;

            var propertyName = attribute.ConstructorArguments[0].Value?.ToString();
            var propertyType = attribute.ConstructorArguments[1].Value as ITypeSymbol;
            var defaultValue = attribute.ConstructorArguments.Length > 2
                ? attribute.ConstructorArguments[2].Value
                : null;

            if (string.IsNullOrEmpty(propertyName) || propertyType == null)
                continue;

            var typeName = GetSimplifiedTypeName(propertyType);

            // 生成StyledProperty字段
            sb.AppendLine($"    public static readonly StyledProperty<{typeName}> {propertyName}Property =");

            if (defaultValue != null && !IsDefaultValue(defaultValue, propertyType))
            {
                var defaultValueString = FormatDefaultValue(defaultValue, propertyType);
                sb.AppendLine($"        AvaloniaProperty.Register<{classSymbol.Name}, {typeName}>(nameof({propertyName}), {defaultValueString});");
            }
            else
            {
                sb.AppendLine($"        AvaloniaProperty.Register<{classSymbol.Name}, {typeName}>(nameof({propertyName}));");
            }

            sb.AppendLine();

            // 生成属性
            sb.AppendLine($"    public {typeName} {propertyName}");
            sb.AppendLine("    {");
            sb.AppendLine($"        get => GetValue({propertyName}Property);");
            sb.AppendLine($"        set => SetValue({propertyName}Property, value);");
            sb.AppendLine("    }");
            sb.AppendLine();
        }

        sb.AppendLine("}");
    }

    private bool IsDefaultValue(object value, ITypeSymbol typeSymbol)
    {
        var typeName = typeSymbol.ToDisplayString();
        return typeName switch
        {
            "bool" => value.Equals(false),
            "string" => string.IsNullOrEmpty(value?.ToString()),
            "double" => value.Equals(0.0),
            "int" => value.Equals(0),
            _ => false
        };
    }

    private string GetSimplifiedTypeName(ITypeSymbol typeSymbol)
    {
        var fullName = typeSymbol.ToDisplayString();
        return fullName switch
        {
            "bool" => "bool",
            "string" => "string",
            "double" => "double",
            "int" => "int",
            "object" => "object",
            "FluentIcons.Common.Symbol" => "Symbol",
            "FluentIcons.Common.IconVariant" => "IconVariant",
            "System.Windows.Input.ICommand" => "ICommand",
            _ => typeSymbol.Name
        };
    }

    private string? FormatDefaultValue(object? value, ITypeSymbol typeSymbol)
    {
        if (value == null) return "null";

        var typeName = typeSymbol.ToDisplayString();

        return typeName switch
        {
            "bool" => value.ToString()?.ToLower() ?? "false",
            "string" => $"\"{value}\"",
            "double" => value.ToString(),
            "int" => value.ToString(),
            _ when typeSymbol.TypeKind == TypeKind.Enum => $"({GetSimplifiedTypeName(typeSymbol)}){value}",
            _ => value.ToString()
        };
    }
}