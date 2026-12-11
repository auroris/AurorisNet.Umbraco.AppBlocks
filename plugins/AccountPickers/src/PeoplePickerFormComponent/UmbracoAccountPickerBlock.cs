using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.AccountPickers;

public sealed record UmbracoAccountPickerSettings : AccountPickerSettings
{
    public UmbracoAccountType AccountType { get; init; }
    public string MemberGroups { get; init; } = "";
    public string UserGroups { get; init; } = "";
    public bool HideUsername { get; init; }
    public override IAccountPickerScope Scope(Guid pageKey, Guid blockKey) => new UmbracoAccountScope(AccountType)
    {
        MemberGroups = MemberGroups,
        UserGroups = UserGroups,
        HideUsername = HideUsername,
    };
    /// <summary>The member's key when the picker offers members; a backoffice User is not offered as themselves.</summary>
    public override string? OwnKey(DataSourceUser user) => AccountType is UmbracoAccountType.Members or UmbracoAccountType.Both ? user.Member?.Key : null;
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
            UseMyDetails = value("useMyDetails") is "1" or "true" or "True",
            MemberGroups = value("memberGroups"),
            UserGroups = value("userGroups"),
            HideUsername = value("hideUsername") is "1" or "true" or "True",
            AccountType = value("accountType") switch {
                "" or "Members" => UmbracoAccountType.Members,
                "Backoffice Users" => UmbracoAccountType.BackofficeUsers,
                "Both" => UmbracoAccountType.Both,
                _ => throw new AccountPickerException("Choose Members, Backoffice Users, or Both.")
            }
        };
    }
}
