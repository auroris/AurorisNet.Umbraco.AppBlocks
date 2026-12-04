namespace AurorisNet.AppBlocks.AccountPickers;

public sealed record UmbracoAccountPickerSettings : AccountPickerSettings
{
    public UmbracoAccountType AccountType { get; init; }
    public override IAccountPickerScope Scope(Guid pageKey, Guid blockKey) => new UmbracoAccountScope(AccountType);
}

public sealed class UmbracoAccountPickerBlock : AccountPickerBlock
{
    public const string AliasName = AurorisNet.AppBlocks.Blocks.AppBlocksAliases.AppUmbracoAccountPicker;
    public override string Alias => AliasName;

    public override UmbracoAccountPickerSettings ReadSettings(Func<string, string> value)
    {
        var identity = value("identityField");
        var name = value("nameField");
        if (identity.Length == 0 || identity == name)
            throw new AccountPickerException("Choose an account key field and a separate display name field if needed.");
        return new() {
            IdentityField = identity, NameField = name,
            Label = value("label"),
            AccountType = value("accountType") switch {
                "" or "Members" => UmbracoAccountType.Members,
                "Backoffice Users" => UmbracoAccountType.BackofficeUsers,
                "Both" => UmbracoAccountType.Both,
                _ => throw new AccountPickerException("Choose Members, Backoffice Users, or Both.")
            }
        };
    }
}
