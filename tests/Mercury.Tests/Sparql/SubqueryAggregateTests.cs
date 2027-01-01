using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Canyala.Mercury.Sparql.Types;
using Canyala.Mercury.Sparql.Execution;
using Canyala.Mercury.Sparql.Parsing;
using Canyala.Mercury.Sparql.Patterns;
using Canyala.Mercury.Storage;
using Canyala.Mercury.Rdf.Turtle;
using Xunit;
using Canyala.Mercury.Sparql.Execution.Operators;

namespace Canyala.Mercury.Tests.Sparql;

/// <summary>
/// Tests for subquery aggregate support.
/// </summary>
public class SubqueryAggregateTests
{
    private readonly ITestOutputHelper _output;

    public SubqueryAggregateTests(ITestOutputHelper output)
    {
        _output = output;
    }

}
