using LightningArc.Analyzers;
using LightningArc.Analyzers.CodeFixes;
using LightningArc.Analyzers.Tests.Verifiers;
using TUnit.Core;

namespace LightningArc.Analyzers.Tests.Analyzers;

/// <summary>
/// Where the <c>using</c> added by a code fix lands, driven through the LARC060 fix.
/// </summary>
public class UsingDirectivesTests
{
    private const string Added = "using LightningArc.Results.AspNetCore;";

    // Everything is fully qualified, so the file needs no `using` of its own.
    private const string Unfixed = "[|() => LightningArc.Results.Result.Success()|]";
    private const string Fixed = "() => LightningArc.Results.Result.Success().ToEndpointResult()";

    private static string Program(string top, string lambda) =>
        $$"""
            {{top}}class Program
            {
                void Main(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder app)
                {
                    Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions.MapGet(app, "/t", {{lambda}});
                }
            }
            """;

    private static Task VerifyAsync(string top, string fixedTop) =>
        CodeFixVerifier<
            MinimalApiResultMappingAnalyzer,
            MinimalApiResultMappingCodeFixProvider
        >.VerifyCodeFixAsync(Program(top, Unfixed), Program(fixedTop, Fixed));

    [Test]
    public async Task Header_Stays_Above_And_Doc_Comment_Stays_On_The_Type() =>
        await VerifyAsync(
            """
            // Copyright (c) Contoso.
            // Licensed under the Apache License 2.0.

            /// <summary>The program.</summary>

            """,
            $$"""
            // Copyright (c) Contoso.
            // Licensed under the Apache License 2.0.

            {{Added}}

            /// <summary>The program.</summary>

            """
        );

    [Test]
    public async Task Doc_Comment_Without_Header_Stays_On_The_Type() =>
        await VerifyAsync(
            """
            /// <summary>The program.</summary>

            """,
            $$"""
            {{Added}}

            /// <summary>The program.</summary>

            """
        );

    [Test]
    public async Task File_Without_Header_Or_Comments_Gets_The_Using_First() =>
        await VerifyAsync(
            "",
            $$"""
            {{Added}}


            """
        );

    [Test]
    public async Task Comment_Attached_To_The_Declaration_Stays_On_It() =>
        await VerifyAsync(
            """
            // Entry point.

            """,
            $$"""
            {{Added}}

            // Entry point.

            """
        );

    [Test]
    public async Task Nullable_Directive_Stays_Above() =>
        await VerifyAsync(
            """
            #nullable enable
            /// <summary>The program.</summary>

            """,
            $$"""
            #nullable enable
            {{Added}}

            /// <summary>The program.</summary>

            """
        );

    [Test]
    public async Task Conditional_Region_Around_The_Type_Stays_Below() =>
        await CodeFixVerifier<
            MinimalApiResultMappingAnalyzer,
            MinimalApiResultMappingCodeFixProvider
        >.VerifyCodeFixAsync(
            Program(
                """
                #if true

                """,
                Unfixed
            ) + """

                #endif
                """,
            Program(
                $$"""
                {{Added}}

                #if true

                """,
                Fixed
            ) + """

                #endif
                """
        );

    [Test]
    public async Task Last_Using_In_A_Conditional_Region_Puts_The_New_One_Before_The_First() =>
        await VerifyAsync(
            """
            // Header.

            using System;
            #if true
            using System.Linq;
            #endif


            """,
            $$"""
            // Header.

            {{Added}}
            using System;
            #if true
            using System.Linq;
            #endif


            """
        );

    [Test]
    public async Task Only_Conditional_Usings_Put_The_New_One_Before_The_Region() =>
        await VerifyAsync(
            """
            #if true
            using System;
            #endif


            """,
            $$"""
            {{Added}}
            #if true
            using System;
            #endif


            """
        );
}
