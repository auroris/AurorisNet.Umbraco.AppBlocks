namespace AurorisNet.AppBlocks.Code;

/// <summary>Resolves compiled implementations of a site's AppBlocks extension points for this request.</summary>
public interface ICompiledTypes
{
    IReadOnlyList<T> Create<T>() where T : class;
}
