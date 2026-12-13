using LightningArc.Analyzers.CodeFixes;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace LightningArc.Analyzers.Tests.Verifiers;

public class CodeFixProbeTests
{
    // A fixture that does not compile would let a "not offered" assertion pass vacuously.
    [Test]
    public async Task Fixture_With_Compiler_Errors_Throws()
    {
        const string code = """
            using System.Collections.Generic;
            using LightningArc.Results;

            class C
            {
                void M(List<Error> es)
                {
                    Error? errors = null;
                    foreach (var e in es) { errors += e; }
                    Missing();
                }
            }
            """;

        InvalidOperationException? thrown = null;
        try
        {
            await CodeFixProbe.GetOfferedKeysAsync<
                ErrorAccumulationInLoopAnalyzer,
                ErrorAccumulationInLoopCodeFixProvider
            >(code);
        }
        catch (InvalidOperationException ex)
        {
            thrown = ex;
        }

        await Assert.That(thrown).IsNotNull();
        await Assert.That(thrown!.Message).Contains("CS0103");
    }
}
