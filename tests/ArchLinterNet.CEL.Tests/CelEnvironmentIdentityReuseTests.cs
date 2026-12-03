using ArchLinterNet.CEL.Diagnostics;
using ArchLinterNet.CEL.Evaluation;
using ArchLinterNet.CEL.Profile;
using ArchLinterNet.CEL.Schema;
using ArchLinterNet.CEL.Values;
using NUnit.Framework;

namespace ArchLinterNet.CEL.Tests;

[TestFixture]
public sealed class CelEnvironmentIdentityReuseTests
{
    [Test]
    public void EnvironmentIdentity_IsReusedByContextsAndCompilationKeys()
    {
        CelContextSchema schema = CreateRecordSchema();
        CelEnvironment environment = CreateEnvironment(
            schema,
            CreateRecordObjectSchema(CelType.Int),
            CreateLabelObjectSchema());
        string expectedIdentity = schema.ComputeEnvironmentIdentity(environment.ObjectSchemas);

        var firstCompilation = environment.CompilePredicate("record.count > 0");
        var firstContext = CreateRecordContext(environment, CelValue.Int(1));
        var secondCompilation = environment.CompilePredicate("record.count > 0");
        var secondContext = CreateRecordContext(environment, CelValue.Int(2));

        Assert.Multiple(() =>
        {
            Assert.That(firstCompilation.IsSuccess, Is.True);
            Assert.That(secondCompilation.IsSuccess, Is.True);
            Assert.That(environment.EnvironmentSchemaIdentity, Is.EqualTo(expectedIdentity));
            Assert.That(firstCompilation.CompilationKey.SchemaIdentity, Is.EqualTo(expectedIdentity));
            Assert.That(firstContext.SchemaIdentity, Is.EqualTo(expectedIdentity));
            Assert.That(firstContext.SchemaIdentity, Is.SameAs(environment.EnvironmentSchemaIdentity));
            Assert.That(secondContext.SchemaIdentity, Is.SameAs(environment.EnvironmentSchemaIdentity));
            Assert.That(firstCompilation.CompilationKey.SchemaIdentity, Is.SameAs(environment.EnvironmentSchemaIdentity));
            Assert.That(secondCompilation.CompilationKey.SchemaIdentity, Is.SameAs(environment.EnvironmentSchemaIdentity));
            Assert.That(firstCompilation.Program!.Evaluate(firstContext).AsBool(), Is.True);
        });
    }

    [Test]
    public void EnvironmentIdentity_RemainsSpecificToTheObjectCatalog()
    {
        CelContextSchema schema = CreateRecordSchema();
        CelEnvironment integerCatalog = CreateEnvironment(schema, CreateRecordObjectSchema(CelType.Int));
        CelEnvironment stringCatalog = CreateEnvironment(schema, CreateRecordObjectSchema(CelType.String));

        var integerCompilation = integerCatalog.CompilePredicate("true");
        var stringCompilation = stringCatalog.CompilePredicate("true");
        var integerContext = CreateRecordContext(integerCatalog, CelValue.Int(1));
        var stringContext = CreateRecordContext(stringCatalog, CelValue.String("1"));
        var mismatch = integerCompilation.Program!.Evaluate(stringContext);

        Assert.Multiple(() =>
        {
            Assert.That(integerCompilation.IsSuccess, Is.True);
            Assert.That(stringCompilation.IsSuccess, Is.True);
            Assert.That(integerCompilation.CompilationKey.SchemaIdentity, Is.Not.EqualTo(stringCompilation.CompilationKey.SchemaIdentity));
            Assert.That(integerContext.SchemaIdentity, Is.Not.EqualTo(stringContext.SchemaIdentity));
            Assert.That(integerContext.SchemaIdentity, Is.SameAs(integerCatalog.EnvironmentSchemaIdentity));
            Assert.That(stringContext.SchemaIdentity, Is.SameAs(stringCatalog.EnvironmentSchemaIdentity));
            Assert.That(integerCompilation.CompilationKey.SchemaIdentity, Is.SameAs(integerCatalog.EnvironmentSchemaIdentity));
            Assert.That(stringCompilation.CompilationKey.SchemaIdentity, Is.SameAs(stringCatalog.EnvironmentSchemaIdentity));
            Assert.That(mismatch.IsSuccess, Is.False);
            Assert.That(mismatch.Diagnostics[0].Code, Is.EqualTo(CelDiagnosticCode.SchemaMismatch));
        });
    }

    [Test]
    public void ConcurrentContextConstruction_ReusesTheEnvironmentIdentity()
    {
        CelEnvironment environment = CreateEnvironment(
            CreateRecordSchema(),
            CreateRecordObjectSchema(CelType.Int),
            CreateLabelObjectSchema());
        var identities = new string[128];

        Parallel.For(0, identities.Length, index =>
        {
            var context = CreateRecordContext(environment, CelValue.Int(index));
            if (!ReferenceEquals(environment.EnvironmentSchemaIdentity, context.SchemaIdentity))
                throw new InvalidOperationException("A context did not reuse its environment schema identity.");

            identities[index] = context.SchemaIdentity;
        });

        Assert.That(identities, Has.All.SameAs(environment.EnvironmentSchemaIdentity));
    }

    [Test]
    public void StandaloneSchemaBuilder_UsesSchemaOnlyIdentity()
    {
        var schemaBuilder = CelContextSchema.CreateBuilder("standalone");
        schemaBuilder.AddVariable("value", CelType.Int);
        CelContextSchema schema = schemaBuilder.Build();

        var context = schema.CreateEvaluationContextBuilder()
            .Set("value", CelValue.Int(1))
            .Build();

        Assert.That(context.SchemaIdentity, Is.SameAs(schema.Identity));
    }

    private static CelContextSchema CreateRecordSchema()
    {
        var builder = CelContextSchema.CreateBuilder("record-schema");
        builder.AddVariable("record", CelType.ObjectOf("record"));
        return builder.Build();
    }

    private static CelObjectSchema CreateRecordObjectSchema(CelType countType)
    {
        var builder = CelObjectSchema.CreateBuilder("record");
        builder.AddMember("count", countType);
        return builder.Build();
    }

    private static CelObjectSchema CreateLabelObjectSchema()
    {
        var builder = CelObjectSchema.CreateBuilder("label");
        builder.AddMember("text", CelType.String);
        return builder.Build();
    }

    private static CelEnvironment CreateEnvironment(
        CelContextSchema schema,
        params CelObjectSchema[] objectSchemas)
    {
        var builder = CelEnvironment.CreateBuilder(CelProfile.V1)
            .WithContextSchema(schema);
        foreach (CelObjectSchema objectSchema in objectSchemas)
            builder.WithObjectSchema(objectSchema);
        return builder.Build();
    }

    private static CelEvaluationContext CreateRecordContext(
        CelEnvironment environment,
        CelValue count)
    {
        CelValue record = CelValue.Object(new CelObjectValue(
            "record",
            new Dictionary<string, CelValue> { ["count"] = count }));

        return environment.CreateEvaluationContextBuilder()
            .Set("record", record)
            .Build();
    }
}
