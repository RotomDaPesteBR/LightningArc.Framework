namespace LightningArc.Data.ADO.SqlBuilder.Definitions;

/// <summary>
/// Configuration options for the SQL query generation process.
/// </summary>
public record SqlBuilderOptions
{
    /// <summary>
    /// Gets a value indicating whether the generated SQL should be formatted with indentation and new lines.
    /// </summary>
    public bool Indented { get; set; } = false;

    /// <summary>
    /// Gets the number of spaces to use for each level of indentation.
    /// </summary>
    public int IndentSize { get; set; } = 4;

    /// <summary>
    /// Gets a value indicating whether table names should be quoted using dialect-specific delimiters.
    /// </summary>
    public bool QuoteTableNames { get; set; } = true;

    /// <summary>
    /// Gets a value indicating whether column names should be quoted using dialect-specific delimiters.
    /// </summary>
    public bool QuoteColumnNames { get; set; } = true;
}
