using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace StateSync.SourceGenerator
{
    /// <summary>
    /// 扫描 [StateObject]，为 partial 类生成状态同步的全部成员：
    /// FieldCount / UsedFieldCount / IsFieldUsed / WriteField / ReadField / WriteInline / ReadInline /
    /// WriteInlineChanged / SameAs / CloneSync / 标量 Changed 事件 / BindSyncContainers。
    /// 支持：标量（bool/int/long/float/double/string/enum）、SyncList&lt;标量或StateObject&gt;、
    /// SyncMap&lt;int|string, 标量或StateObject&gt;、单个嵌套 StateObject。
    /// </summary>
    [Generator]
    public sealed class StateSyncGenerator : IIncrementalGenerator
    {
        const string StateObjectAttribute = "StateSync.StateObjectAttribute";
        const string SyncAttribute = "StateSync.SyncAttribute";

        static readonly DiagnosticDescriptor DuplicateFieldId = new DiagnosticDescriptor(
            "STATESYNC001", "fieldId 重复", "{0} 上 fieldId={1} 被 {2} 和 {3} 同时使用",
            "StateSync", DiagnosticSeverity.Error, isEnabledByDefault: true);

        static readonly DiagnosticDescriptor MissingSetSync = new DiagnosticDescriptor(
            "STATESYNC002", "setter 没有调用 SetSync", "{0}.{1} 标了 [Sync] 但 setter 没有调用 SetSync，字段值变化不会被同步",
            "StateSync", DiagnosticSeverity.Error, isEnabledByDefault: true);

        static readonly DiagnosticDescriptor MismatchedSetSync = new DiagnosticDescriptor(
            "STATESYNC003", "SetSync 的 fieldId 不一致", "{0}.{1} 的 [Sync]={2}，但 setter 里 SetSync 用的是 {3}",
            "StateSync", DiagnosticSeverity.Error, isEnabledByDefault: true);

        static readonly DiagnosticDescriptor UnsupportedType = new DiagnosticDescriptor(
            "STATESYNC004", "字段类型没有编码器", "{0}.{1} 的类型 {2} 暂不支持同步（支持标量、SyncList<T>、SyncMap<TKey,TValue>、[StateObject] 嵌套对象）",
            "StateSync", DiagnosticSeverity.Error, isEnabledByDefault: true);

        static readonly DiagnosticDescriptor UnsupportedElement = new DiagnosticDescriptor(
            "STATESYNC005", "集合元素类型没有编码器", "{0}.{1} 的元素类型 {2} 既不是标量也没有标 [StateObject]",
            "StateSync", DiagnosticSeverity.Error, isEnabledByDefault: true);

        static readonly DiagnosticDescriptor NotPartial = new DiagnosticDescriptor(
            "STATESYNC006", "状态类必须是 partial", "{0} 标了 [StateObject] 但不是 partial class，无法生成同步代码",
            "StateSync", DiagnosticSeverity.Error, isEnabledByDefault: true);

        static readonly DiagnosticDescriptor FieldIdRange = new DiagnosticDescriptor(
            "STATESYNC007", "fieldId 越界", "{0}.{1} 的 fieldId={2} 超出范围，必须在 0~255 之间",
            "StateSync", DiagnosticSeverity.Error, isEnabledByDefault: true);

        static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat;

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var models = context.SyntaxProvider
                .ForAttributeWithMetadataName(
                    StateObjectAttribute,
                    static (node, _) => node is ClassDeclarationSyntax,
                    static (ctx, _) => BuildModel(ctx, out var model) ? model : null)
                .Where(static m => m != null);

            context.RegisterSourceOutput(models, static (spc, model) => Emit(spc, model!));
        }

        enum Shape
        {
            Scalar,
            ScalarList,
            ObjectList,
            ObjectSingle,
            ScalarMap,
            ObjectMap,
        }

        sealed class FieldModel
        {
            public int Id;
            public string Name = "";
            public Shape Shape;
            public string Kind = "";          // string / bool / int / long / float / double
            public bool IsEnum;
            public string TypeName = "";      // 字段或元素/值类型的 C# 类型名
            public string ElementTypeName = ""; // ObjectList/ObjectSingle/ObjectMap 的 StateObject 类型名
            public string MapKeyType = "int";
        }

        sealed class ClassModel
        {
            public string? Namespace;
            public string Name = "";
            public string Accessibility = "";
            public bool HasBaseList;
            public bool HasStateObjectBase;
            public List<FieldModel> Fields = new();       // 自身 + 继承字段（按 fieldId 排序）
            public List<FieldModel> OwnFields = new();    // 仅当前类声明的字段
            public List<Diagnostic> Diagnostics = new();
        }

        static bool BuildModel(GeneratorAttributeSyntaxContext context, out ClassModel model)
        {
            model = null!;
            var symbol = (INamedTypeSymbol)context.TargetSymbol;

            var isPartial = symbol.DeclaringSyntaxReferences
                .Select(r => r.GetSyntax())
                .OfType<ClassDeclarationSyntax>()
                .Any(c => c.Modifiers.Any(SyntaxKind.PartialKeyword));

            var syntaxParts = symbol.DeclaringSyntaxReferences
                .Select(r => r.GetSyntax())
                .OfType<ClassDeclarationSyntax>()
                .ToList();
            var result = new ClassModel
            {
                Namespace = symbol.ContainingNamespace?.IsGlobalNamespace == true ? null : symbol.ContainingNamespace?.ToDisplayString(),
                Name = symbol.Name,
                Accessibility = symbol.DeclaredAccessibility == Accessibility.Public ? "public "
                    : symbol.DeclaredAccessibility == Accessibility.Internal ? "internal " : "",
                HasBaseList = syntaxParts.Any(c => c.BaseList != null && c.BaseList.Types.Count > 0),
            };

            if (!isPartial)
            {
                result.Diagnostics.Add(Diagnostic.Create(NotPartial, symbol.Locations[0], symbol.Name));
                model = result;
                return true;
            }

            var seen = new Dictionary<int, string>();

            // 继承支持：沿基类链收集已标 [StateObject] 的基类上的 [Sync] 字段（基类自身生成代码负责那些字段的读与事件）。
            for (var baseType = symbol.BaseType; baseType != null && baseType.SpecialType != SpecialType.System_Object; baseType = baseType.BaseType)
            {
                if (FindAttribute(baseType, StateObjectAttribute) != null)
                {
                    result.HasStateObjectBase = true;
                }

                foreach (var member in baseType.GetMembers())
                {
                    if (member is not IPropertySymbol baseProperty) continue;
                    if (FindAttribute(baseProperty, SyncAttribute) is not { } baseAttribute) continue;

                    var baseFieldId = (int)baseAttribute.ConstructorArguments[0].Value!;
                    if (baseFieldId < 0 || baseFieldId > 255) continue;
                    if (seen.ContainsKey(baseFieldId)) continue;

                    var baseField = BuildField(baseProperty, baseFieldId, out _);
                    if (baseField == null) continue;
                    seen[baseFieldId] = baseProperty.Name;
                    result.Fields.Add(baseField);
                }
            }

            var semanticModel = context.SemanticModel;

            foreach (var member in symbol.GetMembers())
            {
                if (member is not IPropertySymbol property) continue;
                if (FindAttribute(property, SyncAttribute) is not { } attribute) continue;

                var fieldId = (int)attribute.ConstructorArguments[0].Value!;

                if (fieldId < 0 || fieldId > 255)
                {
                    result.Diagnostics.Add(Diagnostic.Create(FieldIdRange, property.Locations[0], symbol.Name, property.Name, fieldId));
                    continue;
                }

                ValidateSetter(result, property, fieldId, semanticModel);

                if (seen.TryGetValue(fieldId, out var other))
                {
                    result.Diagnostics.Add(Diagnostic.Create(DuplicateFieldId, property.Locations[0], symbol.Name, fieldId, other, property.Name));
                    continue;
                }

                var field = BuildField(property, fieldId, out var error);
                if (field == null)
                {
                    result.Diagnostics.Add(error ?? Diagnostic.Create(UnsupportedType, property.Locations[0], symbol.Name, property.Name, property.Type.ToDisplayString()));
                    continue;
                }

                seen[fieldId] = property.Name;
                result.Fields.Add(field);
                result.OwnFields.Add(field);
            }

            result.Fields.Sort((a, b) => a.Id.CompareTo(b.Id));
            result.OwnFields.Sort((a, b) => a.Id.CompareTo(b.Id));
            model = result;
            return true;
        }

        static void ValidateSetter(ClassModel model, IPropertySymbol property, int fieldId, SemanticModel semanticModel)
        {
            var setter = property.SetMethod;
            var accessor = setter?.DeclaringSyntaxReferences
                .Select(reference => reference.GetSyntax())
                .OfType<AccessorDeclarationSyntax>()
                .FirstOrDefault();

            if (accessor == null)
            {
                model.Diagnostics.Add(Diagnostic.Create(MissingSetSync, property.Locations[0], property.ContainingType.Name, property.Name));
                return;
            }

            var found = false;
            foreach (var invocation in accessor.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (InvokedName(invocation) != "SetSync") continue;

                var argument = invocation.ArgumentList.Arguments.FirstOrDefault();
                if (argument == null) continue;

                found = true;
                var constant = semanticModel.GetConstantValue(argument.Expression);
                if (constant.HasValue && constant.Value is int actual && actual != fieldId)
                {
                    model.Diagnostics.Add(Diagnostic.Create(MismatchedSetSync, argument.GetLocation(), property.ContainingType.Name, property.Name, fieldId, actual));
                }
            }

            if (!found)
            {
                model.Diagnostics.Add(Diagnostic.Create(MissingSetSync, property.Locations[0], property.ContainingType.Name, property.Name));
            }
        }

        static string? InvokedName(InvocationExpressionSyntax invocation)
        {
            switch (invocation.Expression)
            {
                case IdentifierNameSyntax identifier: return identifier.Identifier.Text;
                case GenericNameSyntax generic: return generic.Identifier.Text;
                case MemberAccessExpressionSyntax member: return member.Name.Identifier.Text;
                default: return null;
            }
        }

        static FieldModel? BuildField(IPropertySymbol property, int fieldId, out Diagnostic? error)
        {
            error = null;
            var type = property.Type;

            var scalarKind = MapKind(type);
            if (scalarKind != null)
            {
                return new FieldModel
                {
                    Id = fieldId,
                    Name = property.Name,
                    Shape = Shape.Scalar,
                    Kind = scalarKind,
                    IsEnum = type.TypeKind == TypeKind.Enum,
                    TypeName = type.ToDisplayString(TypeFormat),
                };
            }

            if (type is INamedTypeSymbol named && named.ContainingNamespace?.ToDisplayString() == "StateSync")
            {
                if (named.Name == "SyncList" && named.TypeArguments.Length == 1)
                {
                    var element = named.TypeArguments[0];
                    var elementKind = MapKind(element);
                    if (elementKind != null)
                    {
                        return new FieldModel
                        {
                            Id = fieldId,
                            Name = property.Name,
                            Shape = Shape.ScalarList,
                            Kind = elementKind,
                            IsEnum = element.TypeKind == TypeKind.Enum,
                            TypeName = element.ToDisplayString(TypeFormat),
                        };
                    }

                    if (FindAttribute(element, StateObjectAttribute) != null)
                    {
                        return new FieldModel
                        {
                            Id = fieldId,
                            Name = property.Name,
                            Shape = Shape.ObjectList,
                            ElementTypeName = element.ToDisplayString(TypeFormat),
                        };
                    }

                    error = Diagnostic.Create(UnsupportedElement, property.Locations[0], property.ContainingType.Name, property.Name, element.ToDisplayString());
                    return null;
                }

                if (named.Name == "SyncMap" && named.TypeArguments.Length == 2)
                {
                    var key = named.TypeArguments[0];
                    var value = named.TypeArguments[1];
                    var stringKey = key.SpecialType == SpecialType.System_String;
                    var intKey = key.SpecialType == SpecialType.System_Int32;
                    if (intKey || stringKey)
                    {
                        var valueKind = MapKind(value);
                        if (valueKind != null)
                        {
                            return new FieldModel
                            {
                                Id = fieldId,
                                Name = property.Name,
                                Shape = Shape.ScalarMap,
                                Kind = valueKind,
                                IsEnum = value.TypeKind == TypeKind.Enum,
                                TypeName = value.ToDisplayString(TypeFormat),
                                MapKeyType = stringKey ? "string" : "int",
                            };
                        }

                        if (FindAttribute(value, StateObjectAttribute) != null)
                        {
                            return new FieldModel
                            {
                                Id = fieldId,
                                Name = property.Name,
                                Shape = Shape.ObjectMap,
                                ElementTypeName = value.ToDisplayString(TypeFormat),
                                MapKeyType = stringKey ? "string" : "int",
                            };
                        }

                        error = Diagnostic.Create(UnsupportedElement, property.Locations[0], property.ContainingType.Name, property.Name, value.ToDisplayString());
                        return null;
                    }

                    return null;
                }
            }

            if (type is INamedTypeSymbol nested && nested.ContainingNamespace?.ToDisplayString() != "StateSync" && FindAttribute(nested, StateObjectAttribute) != null)
            {
                return new FieldModel
                {
                    Id = fieldId,
                    Name = property.Name,
                    Shape = Shape.ObjectSingle,
                    ElementTypeName = nested.ToDisplayString(TypeFormat),
                };
            }

            return null;
        }

        static AttributeData? FindAttribute(ISymbol symbol, string attributeName)
        {
            foreach (var attribute in symbol.GetAttributes())
            {
                if (attribute.AttributeClass?.ToDisplayString() == attributeName) return attribute;
            }

            return null;
        }

        static string? MapKind(ITypeSymbol type)
        {
            switch (type.SpecialType)
            {
                case SpecialType.System_String: return "string";
                case SpecialType.System_Boolean: return "bool";
                case SpecialType.System_Int32: return "int";
                case SpecialType.System_Int64: return "long";
                case SpecialType.System_Single: return "float";
                case SpecialType.System_Double: return "double";
            }

            return type.TypeKind == TypeKind.Enum ? "int" : null;
        }

        static string MapKeyType(FieldModel field) => field.MapKeyType == "string" ? "string" : "int";

        static string WriteMapKey(FieldModel field, string expr) => field.MapKeyType == "string"
            ? $"writer.WriteString({expr});"
            : $"writer.WriteString(({expr}).ToString(System.Globalization.CultureInfo.InvariantCulture));";

        static string ReadMapKey(FieldModel field, string varName) => field.MapKeyType == "string"
            ? $"var {varName} = reader.ReadString();"
            : $"var {varName} = int.Parse(reader.ReadString(), System.Globalization.CultureInfo.InvariantCulture);";

        static string WriteValue(string kind, bool isEnum, string expr) => isEnum
            ? $"writer.WriteVarInt((int)({expr}));"
            : $"writer.{WriteMethod(kind)}({expr});";

        static string ReadCastType(string kind) => kind switch
        {
            "string" => "string",
            "bool" => "bool",
            "int" => "int",
            "long" => "long",
            "float" => "float",
            "double" => "double",
            _ => "int",
        };

        static string WriteMethod(string kind) => kind switch
        {
            "string" => "WriteString",
            "bool" => "WriteBool",
            "int" => "WriteVarInt",
            "long" => "WriteVarLong",
            "float" => "WriteFloat",
            "double" => "WriteDouble",
            _ => "WriteVarInt",
        };

        static string ReadMethod(string kind) => kind switch
        {
            "string" => "ReadString",
            "bool" => "ReadBool",
            "int" => "ReadVarInt",
            "long" => "ReadVarLong",
            "float" => "ReadFloat",
            "double" => "ReadDouble",
            _ => "ReadVarInt",
        };

        static string ReadExpr(FieldModel field) => field.IsEnum
            ? $"({field.TypeName})reader.ReadVarInt()"
            : $"reader.{ReadMethod(field.Kind)}()";

        static void Emit(SourceProductionContext context, ClassModel model)
        {
            foreach (var diagnostic in model.Diagnostics) context.ReportDiagnostic(diagnostic);

            if (model.Fields.Count == 0) return;

            var hasContainers = model.Fields.Any(f => f.Shape == Shape.ScalarList || f.Shape == Shape.ObjectList || f.Shape == Shape.ScalarMap || f.Shape == Shape.ObjectMap);

            var sb = new StringBuilder();
            sb.AppendLine("// <auto-generated/>");
            sb.AppendLine("// 由 StateSync.SourceGenerator 生成，不要手改。");
            sb.AppendLine("#nullable enable");
            sb.AppendLine("#pragma warning disable CS8600, CS8601, CS8602, CS8604, CS8605, CS8618, CS8625");
            sb.AppendLine();

            if (model.Namespace != null)
            {
                sb.Append("namespace ").Append(model.Namespace).AppendLine();
                sb.AppendLine("{");
            }

            sb.Append("    ").Append(model.Accessibility).Append("partial class ").Append(model.Name);
            if (!model.HasBaseList)
            {
                sb.Append(" : global::StateSync.SyncObject");
                if (hasContainers) sb.Append(", global::StateSync.ISyncContainerHost");
            }
            else if (hasContainers)
            {
                sb.Append(" : global::StateSync.ISyncContainerHost");
            }
            sb.AppendLine();
            sb.AppendLine("    {");
            sb.AppendLine();

            var fieldCount = model.Fields[model.Fields.Count - 1].Id + 1;
            sb.Append("        public override int FieldCount => ").Append(fieldCount).AppendLine(";");
            sb.Append("        public override int UsedFieldCount => ").Append(model.Fields.Count).AppendLine(";");
            sb.AppendLine();

            sb.AppendLine("        public override bool IsFieldUsed(int fieldId)");
            sb.AppendLine("        {");
            sb.AppendLine("            switch (fieldId)");
            sb.AppendLine("            {");
            foreach (var field in model.Fields)
            {
                sb.Append("                case ").Append(field.Id).AppendLine(": return true;");
            }

            sb.AppendLine("                default: return false;");
            sb.AppendLine("            }");
            sb.AppendLine("        }");
            sb.AppendLine();

            EmitEvents(sb, model);
            EmitBindContainers(sb, model, hasContainers);
            EmitWriteField(sb, model);
            EmitReadField(sb, model);
            EmitInline(sb, model);
            EmitCollectionWriters(sb, model);
            EmitElementHelpers(sb, model);

            sb.AppendLine("    }");
            if (model.Namespace != null) sb.AppendLine("}");

            context.AddSource($"{model.Name}.Sync.g.cs", SourceText.From(sb.ToString(), Encoding.UTF8));
        }

        static void EmitEvents(StringBuilder sb, ClassModel model)
        {
            // 每个同步字段都生成 Changed 事件：参数 (newValue, oldValue)；
            // 标量是值变化，对象/集合字段表示字段被替换或其内容/子树被补丁更新（容器/对象实例原地复用）。
            foreach (var field in model.OwnFields)
            {
                var valueType = FieldValueTypeName(field);
                sb.Append("        /// <summary>字段 ").Append(field.Name).Append(" 变化事件（参数：newValue, oldValue；在补丁整包应用后派发）。</summary>").AppendLine();
                sb.Append("        public event global::System.Action<").Append(valueType).Append(", ").Append(valueType).Append(">? ").Append(field.Name).AppendLine("Changed;");
                sb.AppendLine();
            }

            sb.AppendLine("        protected override void OnSyncFieldChanged(int fieldId, object? oldValue, object? newValue)");
            sb.AppendLine("        {");
            sb.AppendLine("            switch (fieldId)");
            sb.AppendLine("            {");
            foreach (var field in model.OwnFields)
            {
                var valueType = FieldValueTypeName(field);
                sb.Append("                case ").Append(field.Id).AppendLine(":");
                sb.Append("                    { var __h = ").Append(field.Name).AppendLine("Changed;");
                sb.AppendLine("                      if (__h != null)");
                sb.AppendLine("                      {");
                sb.Append("                          var __n = (").Append(valueType).AppendLine(")newValue!;");
                sb.Append("                          var __o = (").Append(valueType).AppendLine(")oldValue!;");
                sb.AppendLine("                          global::StateSync.SyncDispatch.Enqueue(() => __h(__n, __o));");
                sb.AppendLine("                      }");
                sb.AppendLine("                      break; }");
            }

            sb.AppendLine("                default:");
            if (model.HasStateObjectBase)
            {
                sb.AppendLine("                    base.OnSyncFieldChanged(fieldId, oldValue, newValue);");
            }
            sb.AppendLine("                    break;");
            sb.AppendLine("            }");
            sb.AppendLine("        }");
            sb.AppendLine();

            sb.AppendLine("        public override void NotifyAllFields()");
            sb.AppendLine("        {");
            sb.AppendLine("            base.NotifyAllFields();");
            foreach (var field in model.OwnFields)
            {
                sb.Append("            { var __h = ").Append(field.Name).AppendLine("Changed;");
                sb.AppendLine("              if (__h != null)");
                sb.AppendLine("              {");
                sb.Append("                  var __v = ").Append(field.Name).AppendLine(";");
                sb.AppendLine("                  global::StateSync.SyncDispatch.Enqueue(() => __h(__v, __v));");
                sb.AppendLine("              } }");
            }

            sb.AppendLine("        }");
            sb.AppendLine();
        }

        static string FieldValueTypeName(FieldModel field) => field.Shape switch
        {
            Shape.Scalar => field.TypeName,
            Shape.ObjectSingle => field.ElementTypeName,
            Shape.ScalarList => $"global::StateSync.SyncList<{field.TypeName}>",
            Shape.ObjectList => $"global::StateSync.SyncList<{field.ElementTypeName}>",
            Shape.ScalarMap => $"global::StateSync.SyncMap<{MapKeyType(field)}, {field.TypeName}>",
            Shape.ObjectMap => $"global::StateSync.SyncMap<{MapKeyType(field)}, {field.ElementTypeName}>",
            _ => "object",
        };

        static void EmitBindContainers(StringBuilder sb, ClassModel model, bool hasContainers)
        {
            if (!hasContainers) return;

            sb.AppendLine("        void global::StateSync.ISyncContainerHost.BindSyncContainers()");
            sb.AppendLine("        {");
            foreach (var field in model.Fields)
            {
                if (field.Shape != Shape.ScalarList && field.Shape != Shape.ObjectList && field.Shape != Shape.ScalarMap && field.Shape != Shape.ObjectMap) continue;
                sb.Append("            if (").Append(field.Name).Append(" is global::StateSync.ISyncContainerBindable __c").Append(field.Id)
                    .Append(") __c").Append(field.Id).Append(".Bind(this, ").Append(field.Id).AppendLine(");");
            }

            sb.AppendLine("        }");
            sb.AppendLine();
        }

        static void EmitWriteField(StringBuilder sb, ClassModel model)
        {
            sb.AppendLine("        public override void WriteField(global::StateSync.SyncWriter writer, int fieldId)");
            sb.AppendLine("        {");
            sb.AppendLine("            switch (fieldId)");
            sb.AppendLine("            {");

            foreach (var field in model.Fields)
            {
                sb.Append("                case ").Append(field.Id).AppendLine(":");

                switch (field.Shape)
                {
                    case Shape.Scalar:
                        sb.Append("                    ").Append(WriteValue(field.Kind, field.IsEnum, field.Name)).AppendLine();
                        break;

                    case Shape.ScalarList:
                        // 集合先写模式字节（0=整表），再写 count + 元素
                        sb.AppendLine("                    writer.WriteByte(0);");
                        sb.Append("                    writer.WriteVarUInt((uint)(").Append(field.Name).AppendLine("?.Count ?? 0));");
                        sb.Append("                    if (").Append(field.Name).AppendLine(" != null)");
                        sb.Append("                        foreach (var item in ").Append(field.Name).Append(") ").AppendLine(WriteValue(field.Kind, field.IsEnum, "item"));
                        break;

                    case Shape.ObjectList:
                        sb.Append("                    __Write").Append(field.Id).AppendLine("(writer);");
                        break;

                    case Shape.ObjectSingle:
                        sb.Append("                    if (").Append(field.Name).Append(" == null) ").Append(field.Name)
                            .Append(" = new ").Append(field.ElementTypeName).AppendLine("();");
                        sb.Append("                    ").Append(field.Name).AppendLine(".WriteInline(writer);");
                        break;

                    case Shape.ScalarMap:
                    case Shape.ObjectMap:
                        sb.Append("                    __Write").Append(field.Id).AppendLine("(writer);");
                        break;
                }

                sb.AppendLine("                    break;");
            }

            sb.AppendLine("            }");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        static void EmitReadField(StringBuilder sb, ClassModel model)
        {
            sb.AppendLine("        public override void ReadField(global::StateSync.SyncReader reader, int fieldId)");
            sb.AppendLine("        {");
            sb.AppendLine("            switch (fieldId)");
            sb.AppendLine("            {");

            foreach (var field in model.OwnFields)
            {
                sb.Append("                case ").Append(field.Id).AppendLine(": {");

                switch (field.Shape)
                {
                    case Shape.Scalar:
                        sb.Append("                    ").Append(field.Name).Append(" = ").Append(ReadExpr(field)).AppendLine(";");
                        sb.AppendLine("                    break;");
                        sb.AppendLine("                }");
                        continue;

                    case Shape.ScalarList:
                        sb.Append("                    var __list = ").Append(field.Name).AppendLine(";");
                        sb.Append("                    if (__list == null) { __list = new global::StateSync.SyncList<").Append(field.TypeName).Append(">(); ").Append(field.Name).AppendLine(" = __list; }");
                        sb.AppendLine("                    if (reader.ReadByte() == 0)");
                        sb.AppendLine("                    {");
                        sb.AppendLine("                        var __c = (int)reader.ReadVarUInt();");
                        sb.AppendLine("                        for (var __i = 0; __i < __c; __i++)");
                        sb.AppendLine("                        {");
                        sb.Append("                            var __item = ").Append(ReadExpr(field)).AppendLine(";");
                        sb.AppendLine("                            if (__i < __list.Count) __list[__i] = __item; else __list.Add(__item);");
                        sb.AppendLine("                        }");
                        sb.AppendLine("                        while (__list.Count > __c) __list.RemoveAt(__list.Count - 1);");
                        sb.AppendLine("                    }");
                        sb.AppendLine("                    else");
                        sb.AppendLine("                    {");
                        sb.AppendLine("                        var __n = (int)reader.ReadVarUInt();");
                        sb.AppendLine("                        for (var __k = 0; __k < __n; __k++)");
                        sb.AppendLine("                        {");
                        sb.AppendLine("                            var __idx = (int)reader.ReadVarUInt();");
                        sb.Append("                            if (__idx < 0 || __idx >= __list.Count) throw new global::System.IO.InvalidDataException($\"差量下标越界 fieldId=").Append(field.Id).AppendLine(" index={__idx} count={__list.Count}\");");
                        sb.Append("                            __list[__idx] = ").Append(ReadExpr(field)).AppendLine(";");
                        sb.AppendLine("                        }");
                        sb.AppendLine("                    }");
                        sb.Append("                    RaiseFieldChanged(").Append(field.Id).AppendLine(", __list, __list);");
                        break;

                    case Shape.ObjectSingle:
                        sb.Append("                    var __obj = ").Append(field.Name).AppendLine(";");
                        sb.Append("                    if (__obj == null) { __obj = new ").Append(field.ElementTypeName).Append("(); ").Append(field.Name).AppendLine(" = __obj; }");
                        sb.AppendLine("                    __obj.ReadInline(reader);");
                        sb.Append("                    RaiseFieldChanged(").Append(field.Id).AppendLine(", __obj, __obj);");
                        break;

                    case Shape.ObjectList:
                        sb.Append("                    var __olist = ").Append(field.Name).AppendLine(";");
                        sb.Append("                    if (__olist == null) { __olist = new global::StateSync.SyncList<").Append(field.ElementTypeName).Append(">(); ").Append(field.Name).AppendLine(" = __olist; }");
                        sb.AppendLine("                    if (reader.ReadByte() == 0)");
                        sb.AppendLine("                    {");
                        sb.AppendLine("                        var __c = (int)reader.ReadVarUInt();");
                        sb.AppendLine("                        for (var __i = 0; __i < __c; __i++)");
                        sb.AppendLine("                        {");
                        sb.AppendLine("                            if (__i < __olist.Count && __olist[__i] != null) { __olist[__i].ReadInline(reader); __olist.NotifyItemChanged(__i); }");
                        sb.AppendLine("                            else");
                        sb.AppendLine("                            {");
                        sb.Append("                                var __e = new ").Append(field.ElementTypeName).AppendLine("();");
                        sb.AppendLine("                                __e.ReadInline(reader);");
                        sb.AppendLine("                                if (__i < __olist.Count) __olist[__i] = __e; else __olist.Add(__e);");
                        sb.AppendLine("                            }");
                        sb.AppendLine("                        }");
                        sb.AppendLine("                        while (__olist.Count > __c) __olist.RemoveAt(__olist.Count - 1);");
                        sb.AppendLine("                    }");
                        sb.AppendLine("                    else");
                        sb.AppendLine("                    {");
                        sb.AppendLine("                        var __n = (int)reader.ReadVarUInt();");
                        sb.AppendLine("                        for (var __k = 0; __k < __n; __k++)");
                        sb.AppendLine("                        {");
                        sb.AppendLine("                            var __idx = (int)reader.ReadVarUInt();");
                        sb.Append("                            if (__idx < 0 || __idx >= __olist.Count) throw new global::System.IO.InvalidDataException($\"差量下标越界 fieldId=").Append(field.Id).AppendLine(" index={__idx} count={__olist.Count}\");");
                        sb.AppendLine("                            __olist[__idx].ReadInline(reader);");
                        sb.AppendLine("                            __olist.NotifyItemChanged(__idx);");
                        sb.AppendLine("                        }");
                        sb.AppendLine("                    }");
                        sb.Append("                    RaiseFieldChanged(").Append(field.Id).AppendLine(", __olist, __olist);");
                        break;

                    case Shape.ScalarMap:
                        sb.Append("                    var __map = ").Append(field.Name).AppendLine(";");
                        sb.Append("                    if (__map == null) { __map = new global::StateSync.SyncMap<").Append(MapKeyType(field)).Append(", ").Append(field.TypeName).Append(">(); ").Append(field.Name).AppendLine(" = __map; }");
                        sb.AppendLine("                    reader.ReadByte(); // mode：整表/差量都按键增改");
                        sb.AppendLine("                    var __mc = (int)reader.ReadVarUInt();");
                        sb.AppendLine("                    for (var __i = 0; __i < __mc; __i++)");
                        sb.AppendLine("                    {");
                        sb.Append("                        ").AppendLine(ReadMapKey(field, "__key"));
                        sb.Append("                        __map[__key] = ").Append(ReadExpr(field)).AppendLine(";");
                        sb.AppendLine("                    }");
                        sb.Append("                    RaiseFieldChanged(").Append(field.Id).AppendLine(", __map, __map);");
                        break;

                    case Shape.ObjectMap:
                        sb.Append("                    var __omap = ").Append(field.Name).AppendLine(";");
                        sb.Append("                    if (__omap == null) { __omap = new global::StateSync.SyncMap<").Append(MapKeyType(field)).Append(", ").Append(field.ElementTypeName).Append(">(); ").Append(field.Name).AppendLine(" = __omap; }");
                        sb.AppendLine("                    reader.ReadByte();");
                        sb.AppendLine("                    var __oc = (int)reader.ReadVarUInt();");
                        sb.AppendLine("                    for (var __i = 0; __i < __oc; __i++)");
                        sb.AppendLine("                    {");
                        sb.Append("                        ").AppendLine(ReadMapKey(field, "__key"));
                        sb.AppendLine("                        if (__omap.TryGetValue(__key, out var __item) && __item != null)");
                        sb.AppendLine("                        {");
                        sb.AppendLine("                            __item.ReadInline(reader);");
                        sb.AppendLine("                            __omap.NotifyEntryChanged(__key);");
                        sb.AppendLine("                        }");
                        sb.AppendLine("                        else");
                        sb.AppendLine("                        {");
                        sb.Append("                            var __e = new ").Append(field.ElementTypeName).AppendLine("();");
                        sb.AppendLine("                            __e.ReadInline(reader);");
                        sb.AppendLine("                            __omap[__key] = __e;");
                        sb.AppendLine("                        }");
                        sb.AppendLine("                    }");
                        sb.Append("                    RaiseFieldChanged(").Append(field.Id).AppendLine(", __omap, __omap);");
                        break;
                }

                sb.AppendLine("                    break;");
                sb.AppendLine("                }");
            }

            sb.AppendLine("                default:");
            if (model.HasStateObjectBase)
            {
                sb.AppendLine("                    base.ReadField(reader, fieldId);");
                sb.AppendLine("                    break;");
            }
            else
            {
                sb.Append("                    throw new global::System.IO.InvalidDataException($\"未知 fieldId={fieldId} on ").Append(model.Name).AppendLine("\");");
            }
            sb.AppendLine("            }");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        static void EmitInline(StringBuilder sb, ClassModel model)
        {
            sb.AppendLine("        public override void WriteInline(global::StateSync.SyncWriter writer)");
            sb.AppendLine("        {");
            sb.AppendLine("            writer.WriteVarUInt((uint)UsedFieldCount);");
            foreach (var field in model.Fields)
            {
                sb.Append("            writer.WriteByte(").Append(field.Id).AppendLine(");");
                sb.Append("            WriteField(writer, ").Append(field.Id).AppendLine(");");
            }

            sb.AppendLine("        }");
            sb.AppendLine();

            sb.AppendLine("        public override void ReadInline(global::StateSync.SyncReader reader)");
            sb.AppendLine("        {");
            sb.AppendLine("            var __fieldCount = (int)reader.ReadVarUInt();");
            sb.AppendLine("            for (var __i = 0; __i < __fieldCount; __i++) ReadField(reader, reader.ReadByte());");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        static void EmitCollectionWriters(StringBuilder sb, ClassModel model)
        {
            foreach (var field in model.Fields)
            {
                switch (field.Shape)
                {
                    case Shape.ObjectList: EmitObjectListWriter(sb, field); break;
                    case Shape.ScalarMap: EmitScalarMapWriter(sb, field); break;
                    case Shape.ObjectMap: EmitObjectMapWriter(sb, field); break;
                }
            }
        }

        static void EmitObjectListWriter(StringBuilder sb, FieldModel field)
        {
            var shadow = "__shadow" + field.Id;
            var method = "__Write" + field.Id;

            sb.Append("        readonly global::System.Collections.Generic.List<").Append(field.ElementTypeName).Append("> ").Append(shadow).AppendLine(" = new();");
            sb.AppendLine();
            sb.Append("        void ").Append(method).AppendLine("(global::StateSync.SyncWriter writer)");
            sb.AppendLine("        {");
            sb.Append("            var __cur = ").Append(field.Name).AppendLine(";");
            sb.Append("            var __prev = ").Append(shadow).AppendLine(";");
            sb.AppendLine("            var __full = writer.Full || __cur == null || __cur.Count != __prev.Count;");
            sb.AppendLine("            if (!__full)");
            sb.AppendLine("            {");
            sb.AppendLine("                for (var __i = 0; __i < __cur!.Count; __i++)");
            sb.AppendLine("                {");
            sb.AppendLine("                    if (__cur[__i] == null || __prev[__i] == null) { __full = true; break; }");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine();
            sb.AppendLine("            if (__full)");
            sb.AppendLine("            {");
            sb.AppendLine("                __prev.Clear();");
            sb.AppendLine("                writer.WriteByte(0);");
            sb.Append("                writer.WriteVarUInt((uint)(__cur?.Count ?? 0));").AppendLine();
            sb.AppendLine("                if (__cur != null)");
            sb.AppendLine("                {");
            sb.AppendLine("                    foreach (var __item in __cur)");
            sb.AppendLine("                    {");
            sb.AppendLine("                        if (__item == null) writer.WriteVarUInt(0); else __item.WriteInline(writer);");
            sb.Append("                        __prev.Add(__item == null ? null! : (").Append(field.ElementTypeName).AppendLine(")__item.CloneSync());");
            sb.AppendLine("                    }");
            sb.AppendLine("                }");
            sb.AppendLine("                return;");
            sb.AppendLine("            }");
            sb.AppendLine();
            sb.AppendLine("            var __changed = 0;");
            sb.AppendLine("            for (var __i = 0; __i < __cur!.Count; __i++) if (!__cur[__i].SameAs(__prev[__i])) __changed++;");
            sb.AppendLine("            writer.WriteByte(1);");
            sb.AppendLine("            writer.WriteVarUInt((uint)__changed);");
            sb.AppendLine("            for (var __i = 0; __i < __cur.Count; __i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                var __item = __cur[__i];");
            sb.AppendLine("                if (__item.SameAs(__prev[__i])) continue;");
            sb.AppendLine("                writer.WriteVarUInt((uint)__i);");
            sb.AppendLine("                __item.WriteInlineChanged(writer, __prev[__i]);");
            sb.Append("                __prev[__i] = (").Append(field.ElementTypeName).AppendLine(")__item.CloneSync();");
            sb.AppendLine("            }");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        static void EmitScalarMapWriter(StringBuilder sb, FieldModel field)
        {
            var shadow = "__shadow" + field.Id;
            var method = "__Write" + field.Id;
            var valueType = field.TypeName;

            sb.Append("        readonly global::System.Collections.Generic.Dictionary<").Append(MapKeyType(field)).Append(", ").Append(valueType).Append("> ").Append(shadow).AppendLine(" = new();");
            sb.AppendLine();
            sb.Append("        void ").Append(method).AppendLine("(global::StateSync.SyncWriter writer)");
            sb.AppendLine("        {");
            sb.Append("            var __cur = ").Append(field.Name).AppendLine(";");
            sb.Append("            var __prev = ").Append(shadow).AppendLine(";");
            sb.AppendLine("            if (writer.Full || __cur == null)");
            sb.AppendLine("            {");
            sb.AppendLine("                __prev.Clear();");
            sb.AppendLine("                writer.WriteByte(0);");
            sb.AppendLine("                writer.WriteVarUInt((uint)(__cur?.Count ?? 0));");
            sb.AppendLine("                if (__cur != null)");
            sb.AppendLine("                {");
            sb.Append("                    foreach (var __pair in __cur) { ").Append(WriteMapKey(field, "__pair.Key")).Append(' ').Append(WriteValue(field.Kind, field.IsEnum, "__pair.Value")).Append(" __prev[__pair.Key] = __pair.Value; }").AppendLine();
            sb.AppendLine("                }");
            sb.AppendLine("                return;");
            sb.AppendLine("            }");
            sb.AppendLine();
            sb.AppendLine("            var __changed = 0;");
            sb.AppendLine("            foreach (var __pair in __cur)");
            sb.AppendLine("            {");
            sb.Append("                if (!__prev.TryGetValue(__pair.Key, out var __old) || !global::System.Collections.Generic.EqualityComparer<").Append(valueType).AppendLine(">.Default.Equals(__old, __pair.Value)) __changed++;");
            sb.AppendLine("            }");
            sb.AppendLine("            writer.WriteByte(1);");
            sb.AppendLine("            writer.WriteVarUInt((uint)__changed);");
            sb.AppendLine("            foreach (var __pair in __cur)");
            sb.AppendLine("            {");
            sb.Append("                if (__prev.TryGetValue(__pair.Key, out var __old) && global::System.Collections.Generic.EqualityComparer<").Append(valueType).AppendLine(">.Default.Equals(__old, __pair.Value)) continue;");
            sb.Append("                ").Append(WriteMapKey(field, "__pair.Key")).Append(' ').Append(WriteValue(field.Kind, field.IsEnum, "__pair.Value")).AppendLine();
            sb.AppendLine("                __prev[__pair.Key] = __pair.Value;");
            sb.AppendLine("            }");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        static void EmitObjectMapWriter(StringBuilder sb, FieldModel field)
        {
            var shadow = "__shadow" + field.Id;
            var method = "__Write" + field.Id;

            sb.Append("        readonly global::System.Collections.Generic.Dictionary<").Append(MapKeyType(field)).Append(", ").Append(field.ElementTypeName).Append("> ").Append(shadow).AppendLine(" = new();");
            sb.AppendLine();
            sb.Append("        void ").Append(method).AppendLine("(global::StateSync.SyncWriter writer)");
            sb.AppendLine("        {");
            sb.Append("            var __cur = ").Append(field.Name).AppendLine(";");
            sb.Append("            var __prev = ").Append(shadow).AppendLine(";");
            sb.AppendLine("            if (writer.Full || __cur == null)");
            sb.AppendLine("            {");
            sb.AppendLine("                __prev.Clear();");
            sb.AppendLine("                var __fullCount = 0;");
            sb.AppendLine("                if (__cur != null) foreach (var __pair in __cur) if (__pair.Value != null) __fullCount++;");
            sb.AppendLine("                writer.WriteByte(0);");
            sb.AppendLine("                writer.WriteVarUInt((uint)__fullCount);");
            sb.AppendLine("                if (__cur != null)");
            sb.AppendLine("                {");
            sb.AppendLine("                    foreach (var __pair in __cur)");
            sb.AppendLine("                    {");
            sb.AppendLine("                        if (__pair.Value == null) continue;");
            sb.Append("                        ").AppendLine(WriteMapKey(field, "__pair.Key"));
            sb.AppendLine("                        __pair.Value.WriteInline(writer);");
            sb.Append("                        __prev[__pair.Key] = (").Append(field.ElementTypeName).AppendLine(")__pair.Value.CloneSync();");
            sb.AppendLine("                    }");
            sb.AppendLine("                }");
            sb.AppendLine("                return;");
            sb.AppendLine("            }");
            sb.AppendLine();
            sb.AppendLine("            var __changed = 0;");
            sb.AppendLine("            foreach (var __pair in __cur)");
            sb.AppendLine("            {");
            sb.AppendLine("                if (__pair.Value == null) continue;");
            sb.AppendLine("                if (!__prev.TryGetValue(__pair.Key, out var __old) || __old == null || !__pair.Value.SameAs(__old)) __changed++;");
            sb.AppendLine("            }");
            sb.AppendLine("            writer.WriteByte(1);");
            sb.AppendLine("            writer.WriteVarUInt((uint)__changed);");
            sb.AppendLine("            foreach (var __pair in __cur)");
            sb.AppendLine("            {");
            sb.AppendLine("                if (__pair.Value == null) continue;");
            sb.AppendLine("                if (__prev.TryGetValue(__pair.Key, out var __old) && __old != null && __pair.Value.SameAs(__old)) continue;");
            sb.Append("                ").AppendLine(WriteMapKey(field, "__pair.Key"));
            sb.AppendLine("                __pair.Value.WriteInline(writer);");
            sb.Append("                __prev[__pair.Key] = (").Append(field.ElementTypeName).AppendLine(")__pair.Value.CloneSync();");
            sb.AppendLine("            }");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        static void EmitElementHelpers(StringBuilder sb, ClassModel model)
        {
            sb.AppendLine("        public override void WriteInlineChanged(global::StateSync.SyncWriter writer, global::StateSync.SyncObject previous)");
            sb.AppendLine("        {");
            sb.Append("            var __other = (").Append(model.Name).AppendLine(")previous;");
            sb.AppendLine("            var __changed = 0;");
            foreach (var field in model.Fields)
            {
                sb.Append("            if (").Append(DiffExpression(field, "__other")).AppendLine(") __changed++;");
            }

            sb.AppendLine("            writer.WriteVarUInt((uint)__changed);");
            foreach (var field in model.Fields)
            {
                sb.Append("            if (").Append(DiffExpression(field, "__other")).AppendLine(")");
                sb.AppendLine("            {");
                sb.Append("                writer.WriteByte(").Append(field.Id).AppendLine(");");
                sb.Append("                WriteField(writer, ").Append(field.Id).AppendLine(");");
                sb.AppendLine("            }");
            }

            sb.AppendLine("        }");
            sb.AppendLine();

            sb.AppendLine("        public override bool SameAs(global::StateSync.SyncObject other)");
            sb.AppendLine("        {");
            sb.Append("            if (other is not ").Append(model.Name).AppendLine(" __o) return false;");
            sb.Append("            return ");
            for (var i = 0; i < model.Fields.Count; i++)
            {
                if (i > 0) sb.Append(" && ");
                sb.Append(SameExpression(model.Fields[i], "__o"));
            }

            sb.AppendLine(";");
            sb.AppendLine("        }");
            sb.AppendLine();

            // 容器字段的克隆辅助
            foreach (var field in model.Fields)
            {
                if (field.Shape != Shape.ScalarList && field.Shape != Shape.ObjectList && field.Shape != Shape.ScalarMap && field.Shape != Shape.ObjectMap) continue;

                sb.Append("        ").Append(ContainerType(field)).Append(" __Clone").Append(field.Id).AppendLine("()");
                sb.AppendLine("        {");
                sb.Append("            var __src = ").Append(field.Name).AppendLine(";");
                sb.Append("            if (__src == null) return null!;").AppendLine();

                switch (field.Shape)
                {
                    case Shape.ScalarList:
                        sb.Append("            var __copy = new global::StateSync.SyncList<").Append(field.TypeName).AppendLine(">();");
                        sb.AppendLine("            foreach (var __i in __src) __copy.Add(__i);");
                        break;

                    case Shape.ObjectList:
                        sb.Append("            var __copy = new global::StateSync.SyncList<").Append(field.ElementTypeName).AppendLine(">();");
                        sb.Append("            foreach (var __i in __src) __copy.Add(__i == null ? null! : (").Append(field.ElementTypeName).AppendLine(")__i.CloneSync());");
                        break;

                    case Shape.ScalarMap:
                        sb.Append("            var __copy = new global::StateSync.SyncMap<").Append(MapKeyType(field)).Append(", ").Append(field.TypeName).AppendLine(">();");
                        sb.AppendLine("            foreach (var __p in __src) __copy[__p.Key] = __p.Value;");
                        break;

                    case Shape.ObjectMap:
                        sb.Append("            var __copy = new global::StateSync.SyncMap<").Append(MapKeyType(field)).Append(", ").Append(field.ElementTypeName).AppendLine(">();");
                        sb.Append("            foreach (var __p in __src) __copy[__p.Key] = __p.Value == null ? null! : (").Append(field.ElementTypeName).AppendLine(")__p.Value.CloneSync();");
                        break;
                }

                sb.AppendLine("            return __copy;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            sb.AppendLine("        public override global::StateSync.SyncObject CloneSync()");
            sb.AppendLine("        {");
            sb.Append("            var __clone = new ").Append(model.Name).AppendLine("()");
            sb.AppendLine("            {");
            foreach (var field in model.Fields)
            {
                sb.Append("                ").Append(field.Name).Append(" = ");
                switch (field.Shape)
                {
                    case Shape.ObjectSingle:
                        sb.Append(field.Name).Append(" == null ? null! : (").Append(field.ElementTypeName).Append(')').Append(field.Name).AppendLine(".CloneSync(),");
                        break;
                    case Shape.ScalarList:
                    case Shape.ObjectList:
                    case Shape.ScalarMap:
                    case Shape.ObjectMap:
                        sb.Append("__Clone").Append(field.Id).AppendLine("(),");
                        break;
                    default:
                        sb.Append(field.Name).AppendLine(",");
                        break;
                }
            }

            sb.AppendLine("            };");
            sb.AppendLine("            return __clone;");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        static string ContainerType(FieldModel field) => field.Shape switch
        {
            Shape.ScalarList => $"global::StateSync.SyncList<{field.TypeName}>",
            Shape.ObjectList => $"global::StateSync.SyncList<{field.ElementTypeName}>",
            Shape.ScalarMap => $"global::StateSync.SyncMap<{MapKeyType(field)}, {field.TypeName}>",
            Shape.ObjectMap => $"global::StateSync.SyncMap<{MapKeyType(field)}, {field.ElementTypeName}>",
            _ => "object",
        };

        static string DiffExpression(FieldModel field, string other) => field.Shape switch
        {
            Shape.Scalar => $"!global::System.Collections.Generic.EqualityComparer<{field.TypeName}>.Default.Equals({field.Name}, {other}.{field.Name})",
            Shape.ObjectSingle => $"({field.Name} == null ? {other}.{field.Name} != null : {other}.{field.Name} == null || !{field.Name}.SameAs({other}.{field.Name}))",
            Shape.ScalarList => $"!global::StateSync.SyncValue.ScalarListEquals({field.Name}, {other}.{field.Name})",
            Shape.ObjectList => $"!global::StateSync.SyncValue.ObjectListEquals({field.Name}, {other}.{field.Name})",
            Shape.ScalarMap => $"!global::StateSync.SyncValue.ScalarMapEquals({field.Name}, {other}.{field.Name})",
            Shape.ObjectMap => $"!global::StateSync.SyncValue.ObjectMapEquals({field.Name}, {other}.{field.Name})",
            _ => "false",
        };

        static string SameExpression(FieldModel field, string other) => field.Shape switch
        {
            Shape.Scalar => $"global::System.Collections.Generic.EqualityComparer<{field.TypeName}>.Default.Equals({field.Name}, {other}.{field.Name})",
            Shape.ObjectSingle => $"({field.Name} == null ? {other}.{field.Name} == null : {other}.{field.Name} != null && {field.Name}.SameAs({other}.{field.Name}))",
            Shape.ScalarList => $"global::StateSync.SyncValue.ScalarListEquals({field.Name}, {other}.{field.Name})",
            Shape.ObjectList => $"global::StateSync.SyncValue.ObjectListEquals({field.Name}, {other}.{field.Name})",
            Shape.ScalarMap => $"global::StateSync.SyncValue.ScalarMapEquals({field.Name}, {other}.{field.Name})",
            Shape.ObjectMap => $"global::StateSync.SyncValue.ObjectMapEquals({field.Name}, {other}.{field.Name})",
            _ => "true",
        };
    }
}
