using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using AurorisNet.AppBlocks.AccountPickers;
using AurorisNet.AppBlocks.Blocks;
using HtmlAgilityPack;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Tests;

[Collection("Standalone Umbraco")]
public sealed class AccountPickerHttpTests
{
    [Fact]
    public async Task Published_scope_controls_lookup_and_save_and_the_form_reopens_with_canonical_values()
    {
        await using var site = await BlockSite.StartAsync();
        var member = site.CreateMember("picker.member", "member@example.invalid", "Picker Example");
        var retiring = site.CreateMember("picker.retiring", "retiring@example.invalid", "Retiring member");
        var user = await site.CreateUserAsync("picker.user", "user@example.invalid", "Picker Example");
        var memberKey = member.Key.ToString("D");
        var userKey = "backoffice:" + user.Key.ToString("D");
        var content = BlockPages.Empty();
        (Guid Form, Guid Picker) Add(string scope, bool bindName = true, bool hiddenName = false)
        {
            var picker = BlockPages.Add(content, UmbracoAccountPickerBlock.AliasName,
                ("identityField", "notes"), ("nameField", bindName ? "item" : ""), ("accountType", scope));
            var form = BlockPages.FormBlock(content, "orders.lines", [picker,
                BlockPages.Add(content, "appText", ("field", "notes")), BlockPages.Add(content, "appText", ("field", "item"), ("hidden", hiddenName ? "1" : "0"))], []);
            BlockPages.Layout(content).Add(form);
            return (Guid.Parse(form["contentKey"]!.ToString()), Guid.Parse(picker["contentKey"]!.ToString()));
        }
        var members = Add("Members");
        var users = Add("Backoffice Users", hiddenName: true);
        var both = Add("Both", bindName: false);
        using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentService>();
#pragma warning disable CS0618
        var page = contents.GetById(BlockSite.FormPageKey)!;
        page.SetValue(BlockSite.BodyAlias, content.ToJsonString());
        Assert.True(contents.Save(page).Success);
        var published = contents.Publish(page, ["*"]);
        Assert.True(published.Success, string.Join(" ", published.EventMessages?.GetAll().Select(m => m.Message) ?? []));
#pragma warning restore CS0618
        string Url(Guid picker) => $"/api/account-picker/{page.Key}/{picker}";
        using var anonymous = site.CreateClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.GetAsync(Url(both.Picker) + "?s=Picker")).StatusCode);
        using var client = await site.SignInMemberAsync(member);
        var html = await client.GetStringAsync("/orders-form/");
        var document = new HtmlDocument();
        document.LoadHtml(html);
        HtmlNode Picker(Guid key) => Assert.Single(document.DocumentNode.Descendants("div"),
            node => node.Attributes.Contains("data-app-account-picker") && node.GetAttributeValue("data-endpoint", "").Contains(Url(key), StringComparison.Ordinal));
        Assert.Null(Picker(members.Picker).SelectSingleNode(".//input[@data-current-name]"));
        Assert.NotNull(Picker(users.Picker).SelectSingleNode(".//input[@data-current-name]"));
        Assert.NotNull(Picker(both.Picker).SelectSingleNode(".//input[@data-current-name]"));

        async Task<string[]> Keys(Guid picker, string query)
        {
            using var response = await client.GetAsync(Url(picker) + "?s=" + Uri.EscapeDataString(query));
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            Assert.True(response.Headers.CacheControl?.NoStore);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            return body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()!).ToArray();
        }
        Assert.Equal([memberKey], await Keys(members.Picker, "picker.member"));
        Assert.Equal([userKey], await Keys(users.Picker, "picker.user"));
        Assert.Equal(2, (await Keys(both.Picker, "Picker Example")).Distinct().Count());
        Assert.Single(await Keys(members.Picker, "picker.retiring"));
        retiring.IsApproved = false;
#pragma warning disable CS0618
        scope.ServiceProvider.GetRequiredService<IMemberService>().Save(retiring);
#pragma warning restore CS0618
        Assert.Empty(await Keys(members.Picker, "picker.retiring"));
        // A locked-out account is offered no more than one that is not approved.
        var locked = site.CreateMember("picker.locked", "locked@example.invalid", "Locked member");
        Assert.Single(await Keys(members.Picker, "picker.locked"));
        locked.IsLockedOut = true;
#pragma warning disable CS0618
        scope.ServiceProvider.GetRequiredService<IMemberService>().Save(locked);
#pragma warning restore CS0618
        Assert.Empty(await Keys(members.Picker, "picker.locked"));
        foreach (var gone in new[] { retiring, locked })
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync(Url(members.Picker) + "?key=" + gone.Key.ToString("D"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync(Url(members.Picker) + "?key=" + userKey)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url(both.Picker) + "?s=Picker&key=" + memberKey)).StatusCode);
        // A search takes 2 to 256 characters, and an account answers to one spelling of its key, so a stored value has one form.
        foreach (var query in new[] { "?s=a", "?s=%20p%20", "?s=" + new string('p', 257), "?key=" + memberKey.ToUpperInvariant(), "?key=" + member.Key.ToString("N"),
            "?key=" + Uri.EscapeDataString("{" + memberKey + "}"), "?key=" + Uri.EscapeDataString(" " + memberKey), "?key=" + Uri.EscapeDataString(userKey.ToUpperInvariant()),
            "?key=" + Uri.EscapeDataString("backoffice:" + user.Key.ToString("N")) })
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync(Url(both.Picker) + query)).StatusCode);
        foreach (var key in new[] { memberKey, userKey })
        {
            var found = await client.GetFromJsonAsync<JsonElement>(Url(both.Picker) + "?key=" + Uri.EscapeDataString(key));
            Assert.Equal(key, found.GetProperty("person").GetProperty("key").GetString());
        }

        var form = new FormsClient(client, "", page.Key, members.Form);
        var row = await form.LoadAsync("1");
        Assert.True(row.IsSuccess, row.Body.ToString());
        var wrongType = await form.UpdateAsync("1", row.RecordChecksum, new { notes = userKey, item = "Posted name" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongType.Response.StatusCode);
        var retired = await form.UpdateAsync("1", row.RecordChecksum, new { notes = retiring.Key.ToString("D"), item = "Posted name" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, retired.Response.StatusCode);
        var lockedOut = await form.UpdateAsync("1", row.RecordChecksum, new { notes = locked.Key.ToString("D"), item = "Posted name" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, lockedOut.Response.StatusCode);
        var respelled = await form.UpdateAsync("1", row.RecordChecksum, new { notes = memberKey.ToUpperInvariant(), item = "Posted name" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, respelled.Response.StatusCode);
        var linked = await form.UpdateAsync("1", row.RecordChecksum, new { notes = memberKey, item = "Posted name" });
        Assert.True(linked.IsSuccess, linked.Body.ToString());
        var reopened = await form.LoadAsync("1");
        Assert.Equal(memberKey, reopened.Values.GetProperty("notes").GetString());
        Assert.Equal(member.Name, reopened.Values.GetProperty("item").GetString());
        var unchanged = await form.UpdateAsync("1", reopened.RecordChecksum, new { item = "Changed in the browser" });
        Assert.Equal(member.Name, unchanged.Values.GetProperty("item").GetString());
        var missingName = await form.UpdateAsync("1", unchanged.RecordChecksum, new { notes = (string?)null, item = "Posted name" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missingName.Response.StatusCode);
        var keyOnly = new FormsClient(client, "", page.Key, both.Form);
        row = await keyOnly.LoadAsync("1");
        var cleared = await keyOnly.UpdateAsync("1", row.RecordChecksum, new { notes = (string?)null });
        Assert.True(cleared.IsSuccess, cleared.Body.ToString());
        Assert.Equal(JsonValueKind.Null, cleared.Values.GetProperty("notes").ValueKind);
        Assert.Equal(member.Name, cleared.Values.GetProperty("item").GetString());

        var conflicting = BlockPages.Empty();
        var duplicateBindings = BlockPages.FormBlock(conflicting, "orders.lines", [
            BlockPages.Add(conflicting, "appText", ("field", "notes")),
            BlockPages.Add(conflicting, UmbracoAccountPickerBlock.AliasName, ("identityField", "notes"), ("accountType", "Members")),
            BlockPages.Add(conflicting, UmbracoAccountPickerBlock.AliasName, ("identityField", "notes"), ("accountType", "Backoffice Users"))], []);
        BlockPages.Layout(conflicting).Add(duplicateBindings);
        var validator = scope.ServiceProvider.GetRequiredService<AppBlocksValidator>();
        await validator.LoadAsync();
        Assert.Contains(validator.Validate(conflicting.ToJsonString()), e => e.Contains("its own writable text field for 'notes'"));
    }

    [Fact]
    public async Task Use_my_details_selects_the_callers_own_account_only_where_the_picker_offers_it()
    {
        await using var site = await BlockSite.StartAsync();
        var member = site.CreateMember("picker.self", "self@example.invalid", "Self Example");
        var content = BlockPages.Empty();
        Guid Add(string scope, bool offer)
        {
            var picker = BlockPages.Add(content, UmbracoAccountPickerBlock.AliasName, ("identityField", "notes"), ("nameField", "item"),
                ("accountType", scope), ("useMyDetails", offer ? "1" : "0"));
            var form = BlockPages.FormBlock(content, "orders.lines", [picker,
                BlockPages.Add(content, "appText", ("field", "notes")), BlockPages.Add(content, "appText", ("field", "item"))], []);
            BlockPages.Layout(content).Add(form);
            return Guid.Parse(picker["contentKey"]!.ToString());
        }
        var members = Add("Members", offer: true);
        var users = Add("Backoffice Users", offer: true);
        var plain = Add("Members", offer: false);
        using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentService>();
#pragma warning disable CS0618
        var page = contents.GetById(BlockSite.FormPageKey)!;
        page.SetValue(BlockSite.BodyAlias, content.ToJsonString());
        Assert.True(contents.Save(page).Success);
        var published = contents.Publish(page, ["*"]);
        Assert.True(published.Success, string.Join(" ", published.EventMessages?.GetAll().Select(m => m.Message) ?? []));
#pragma warning restore CS0618
        using var client = await site.SignInMemberAsync(member);
        var document = new HtmlDocument();
        document.LoadHtml(await client.GetStringAsync("/orders-form/"));
        bool Offers(Guid picker) => Assert.Single(document.DocumentNode.Descendants("div"), node => node.Attributes.Contains("data-app-account-picker")
            && node.GetAttributeValue("data-endpoint", "").Contains(picker.ToString(), StringComparison.Ordinal)).SelectSingleNode(".//button[@data-use-my-details]") is not null;
        Assert.True(Offers(members));
        Assert.True(Offers(users));
        Assert.False(Offers(plain));

        string Url(Guid picker) => $"/api/account-picker/{page.Key}/{picker}";
        using (var mine = await client.GetAsync(Url(members) + "?own=1"))
        {
            Assert.True(mine.IsSuccessStatusCode, await mine.Content.ReadAsStringAsync());
            Assert.True(mine.Headers.CacheControl?.NoStore);
            var person = (await mine.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("person");
            Assert.Equal(member.Key.ToString("D"), person.GetProperty("key").GetString());
            Assert.Equal(member.Name, person.GetProperty("displayName").GetString());
        }
        // A member is not one of a Backoffice Users picker's accounts.
        using (var none = await client.GetAsync(Url(users) + "?own=1"))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, none.StatusCode);
            Assert.Equal("Your account is not available in this picker.", (await none.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url(members) + "?own=1&s=Self")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url(members) + "?own=1&key=" + member.Key.ToString("D"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url(members) + "?own=true")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url(plain) + "?own=1")).StatusCode);
    }

    [Fact]
    public async Task A_view_only_form_shows_the_stored_account_by_name_and_searches_nothing()
    {
        await using var site = await BlockSite.StartAsync();
        var member = site.CreateMember("picker.viewer", "viewer@example.invalid", "Viewer Example");
        var memberKey = member.Key.ToString("D");
        var content = BlockPages.Empty();
        // The same key-only picker in a form that edits the record and in one that only shows it.
        (Guid Form, Guid Picker) Add(bool viewOnly)
        {
            var picker = BlockPages.Add(content, UmbracoAccountPickerBlock.AliasName, ("identityField", "notes"), ("accountType", "Members"));
            var form = BlockPages.FormBlock(content, "orders.lines", [picker, BlockPages.Add(content, "appText", ("field", "notes"))], []);
            if (viewOnly)
            {
                var formBlock = content["contentData"]!.AsArray().Single(item => item!["key"]!.GetValue<string>() == form["contentKey"]!.GetValue<string>())!;
                BlockPages.SetValue(BlockPages.Value(formBlock, "formInterface")!["contentData"]![0]!, "viewOnly", "1");
            }
            BlockPages.Layout(content).Add(form);
            return (Guid.Parse(form["contentKey"]!.ToString()), Guid.Parse(picker["contentKey"]!.ToString()));
        }
        var editing = Add(viewOnly: false);
        var viewing = Add(viewOnly: true);
        using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentService>();
#pragma warning disable CS0618
        var page = contents.GetById(BlockSite.FormPageKey)!;
        page.SetValue(BlockSite.BodyAlias, content.ToJsonString());
        Assert.True(contents.Save(page).Success);
        var published = contents.Publish(page, ["*"]);
        Assert.True(published.Success, string.Join(" ", published.EventMessages?.GetAll().Select(m => m.Message) ?? []));
#pragma warning restore CS0618
        using var client = await site.SignInMemberAsync(member);
        var form = new FormsClient(client, "", page.Key, editing.Form);
        var row = await form.LoadAsync("1");
        Assert.True(row.IsSuccess, row.Body.ToString());
        Assert.True((await form.UpdateAsync("1", row.RecordChecksum, new { notes = memberKey })).IsSuccess);

        var url = $"/api/account-picker/{page.Key}/{viewing.Picker}";
        var record = "&appPageQuery=" + Uri.EscapeDataString("?id=1");
        using (var shown = await client.GetAsync(url + "?key=" + memberKey + record))
        {
            Assert.True(shown.IsSuccessStatusCode, await shown.Content.ReadAsStringAsync());
            Assert.Equal(member.Name, (await shown.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("person").GetProperty("displayName").GetString());
        }
        // Only the record's own key is shown, and nobody searches from a form that only shows the record.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(url + "?key=999999" + record)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(url + "?s=Viewer" + record)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/account-picker/{page.Key}/{editing.Picker}?s=Viewer" + record)).StatusCode);
    }

    [Fact]
    public async Task A_picker_that_Security_omits_leaves_its_fields_read_only()
    {
        await using var site = await BlockSite.StartAsync();
        var member = site.CreateMember("picker.omitted", "omitted@example.invalid", "Omitted Example");
        var memberKey = member.Key.ToString("D");
        var content = BlockPages.Empty();
        // The picker's Security admits only the Sprocket record. The second form instead always omits its name field.
        JsonNode Omitted(JsonNode layout, bool recordCondition = false)
        {
            var condition = Guid.NewGuid().ToString();
            var block = content["contentData"]!.AsArray().Single(item => item!["key"]!.GetValue<string>() == layout["contentKey"]!.GetValue<string>())!;
            var rule = new JsonObject { ["key"] = condition, ["contentTypeKey"] = BlockDefinitionKeys.Key("appSecurityCondition").ToString(), ["values"] = new JsonArray() };
            BlockPages.SetValue(rule, "comparison", recordCondition ? "Is" : "Never rendered");
            if (recordCondition) { BlockPages.SetValue(rule, "item", "item"); BlockPages.SetValue(rule, "literal", "Sprocket"); }
            block["values"]!.AsArray().Add(new JsonObject {
                ["alias"] = BlockConditions.Security, ["culture"] = null, ["segment"] = null,
                ["value"] = new JsonObject {
                    ["contentData"] = new JsonArray(rule),
                    ["settingsData"] = new JsonArray(),
                    ["expose"] = new JsonArray(new JsonObject { ["contentKey"] = condition, ["culture"] = null, ["segment"] = null }),
                    ["layout"] = new JsonObject { ["Umbraco.BlockList"] = new JsonArray(new JsonObject { ["contentKey"] = condition, ["settingsKey"] = null }) },
                },
            });
            return layout;
        }
        Guid Add(bool omitPicker)
        {
            var picker = BlockPages.Add(content, UmbracoAccountPickerBlock.AliasName, ("identityField", "notes"), ("nameField", "item"), ("accountType", "Members"));
            var name = BlockPages.Add(content, "appText", ("field", "item"));
            var form = BlockPages.FormBlock(content, "orders.lines", [omitPicker ? Omitted(picker, recordCondition: true) : picker,
                BlockPages.Add(content, "appText", ("field", "notes")), omitPicker ? name : Omitted(name), BlockPages.Add(content, "appNumber", ("field", "quantity"))], []);
            BlockPages.Layout(content).Add(form);
            return Guid.Parse(form["contentKey"]!.ToString());
        }
        // The picker's own Security omits it, or the Security of one field it writes does.
        var pickerOmitted = Add(omitPicker: true);
        BlockPages.SetValue(BlockPages.Blocks(content, "appForm").Single(), "sidePanel", "1");
        var nameOmitted = Add(omitPicker: false);
        using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentService>();
#pragma warning disable CS0618
        var page = contents.GetById(BlockSite.FormPageKey)!;
        page.SetValue(BlockSite.BodyAlias, content.ToJsonString());
        Assert.True(contents.Save(page).Success);
        var published = contents.Publish(page, ["*"]);
        Assert.True(published.Success, string.Join(" ", published.EventMessages?.GetAll().Select(m => m.Message) ?? []));
#pragma warning restore CS0618
        using var client = await site.SignInMemberAsync(member);

        // Only the picker checks a key against its accounts, so without it the form takes none.
        var form = new FormsClient(client, "", page.Key, pickerOmitted);
        var row = await form.LoadAsync("1");
        Assert.True(row.IsSuccess, row.Body.ToString());
        var posted = await form.UpdateAsync("1", row.RecordChecksum, new { notes = memberKey, item = "Posted name" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, posted.Response.StatusCode);
        Assert.True(posted.Errors.TryGetProperty("notes", out _) && posted.Errors.TryGetProperty("item", out _), posted.Body.ToString());
        Assert.Equal(["item", "notes"], row.Body.GetProperty("record").GetProperty("readOnlyFields").EnumerateArray().Select(field => field.GetString()!).Order().ToArray());
        var other = await form.UpdateAsync("1", row.RecordChecksum, new { quantity = 3 });
        Assert.True(other.IsSuccess, other.Body.ToString());
        var reopened = await form.LoadAsync("1");
        Assert.Equal(JsonValueKind.Null, reopened.Values.GetProperty("notes").ValueKind);
        Assert.Equal("Bearing", reopened.Values.GetProperty("item").GetString());
        Assert.Equal(3m, decimal.Parse(reopened.Values.GetProperty("quantity").ToString(), System.Globalization.CultureInfo.InvariantCulture));

        form = new FormsClient(client, "", page.Key, nameOmitted);
        row = await form.LoadAsync("1");
        Assert.True(row.IsSuccess, row.Body.ToString());
        Assert.False(row.Values.TryGetProperty("item", out _));
        posted = await form.UpdateAsync("1", row.RecordChecksum, new { notes = memberKey });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, posted.Response.StatusCode);
        Assert.Equal("notes", Assert.Single(row.Body.GetProperty("record").GetProperty("readOnlyFields").EnumerateArray()).GetString());

        // The page shows the fields without the picker, and locked.
        var html = await client.GetStringAsync("/orders-form/?id=1");
        Assert.DoesNotContain("data-app-account-picker", html);
        Assert.Contains("data-render-query=\"true\"", html);
        Assert.DoesNotContain("/account-picker.js", html);
        using var panelRequest = new HttpRequestMessage(HttpMethod.Get, "/orders-form/?id=2");
        panelRequest.Headers.Add("X-AppBlocks-Panel", $"app-form-{pickerOmitted:N}");
        using var panel = await client.SendAsync(panelRequest);
        panel.EnsureSuccessStatusCode();
        Assert.Contains("data-app-account-picker", await panel.Content.ReadAsStringAsync());
        using var assets = JsonDocument.Parse(panel.Headers.GetValues("X-AppBlocks-Panel-Assets").Single());
        Assert.Contains("/App_Plugins/ApplicationBlocks/account-picker.css", assets.RootElement.GetProperty("stylesheets").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(["/App_Plugins/ApplicationBlocks/account-picker.js"], assets.RootElement.GetProperty("modules").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Count(html, "(?s)<input [^>]*name=\"notes\"[^>]* disabled"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "(?s)<input [^>]*name=\"item\"[^>]* disabled"));

        // A non-insertable form with an item-based Read Only picker cannot be bypassed by omitting appPageQuery.
        var rootSources = contents.GetRootContent().Single(c => c.ContentType.Alias == AurorisNet.AppBlocks.DataSources.DataSourceSchema.RootAlias);
        var updateOnly = contents.Create("Orders lines update only", rootSources.Id, AurorisNet.AppBlocks.DataSources.DataSourceSchema.SqlAlias);
        updateOnly.SetValue("access", "Public");
        updateOnly.SetValue("alias", "orders.lines.updateOnly");
        updateOnly.SetValue("connection", AurorisNet.AppBlocks.Connections.ConnectionCatalog.ApplicationConnection);
        updateOnly.SetValue("source", "ORDER_LINES");
        updateOnly.SetValue("keyColumns", "LINE_ID");
        updateOnly.SetValue("allowInsert", 0);
        updateOnly.SetValue("allowUpdate", 1);
        updateOnly.SetValue("allowDelete", 0);
        updateOnly.SetValue("concurrencyMode", nameof(AurorisNet.AppBlocks.DataSources.DataSourceConcurrency.Checksum));
#pragma warning disable CS0618
        Assert.True(contents.Save(updateOnly).Success);
        Assert.True(contents.Publish(updateOnly, ["*"]).Success);
#pragma warning restore CS0618
        var guardedPicker = BlockPages.Add(content, UmbracoAccountPickerBlock.AliasName, ("identityField", "notes"), ("nameField", "item"), ("accountType", "Members"));
        var readOnlyCondition = Guid.NewGuid().ToString();
        var pickerData = content["contentData"]!.AsArray().Single(item => item!["key"]!.GetValue<string>() == guardedPicker["contentKey"]!.GetValue<string>())!;
        pickerData["values"]!.AsArray().Add(new JsonObject {
            ["alias"] = BlockConditions.ReadOnly, ["culture"] = null, ["segment"] = null,
            ["value"] = new JsonObject {
                ["contentData"] = new JsonArray(new JsonObject {
                    ["key"] = readOnlyCondition, ["contentTypeKey"] = BlockDefinitionKeys.Key("appReadOnlyCondition").ToString(),
                    ["values"] = new JsonArray(
                        new JsonObject { ["alias"] = "comparison", ["culture"] = null, ["segment"] = null, ["value"] = "Is" },
                        new JsonObject { ["alias"] = "item", ["culture"] = null, ["segment"] = null, ["value"] = "item" },
                        new JsonObject { ["alias"] = "literal", ["culture"] = null, ["segment"] = null, ["value"] = "Bearing" }),
                }),
                ["settingsData"] = new JsonArray(),
                ["expose"] = new JsonArray(new JsonObject { ["contentKey"] = readOnlyCondition, ["culture"] = null, ["segment"] = null }),
                ["layout"] = new JsonObject { ["Umbraco.BlockList"] = new JsonArray(new JsonObject { ["contentKey"] = readOnlyCondition, ["settingsKey"] = null }) },
            },
        });
        var guardedForm = BlockPages.FormBlock(content, "orders.lines.updateOnly", [guardedPicker,
            BlockPages.Add(content, "appText", ("field", "notes")), BlockPages.Add(content, "appText", ("field", "item"))], []);
        BlockPages.Layout(content).Add(guardedForm);
#pragma warning disable CS0618
        page.SetValue(BlockSite.BodyAlias, content.ToJsonString());
        Assert.True(contents.Save(page).Success);
        published = contents.Publish(page, ["*"]);
        Assert.True(published.Success, string.Join(" ", published.EventMessages?.GetAll().Select(m => m.Message) ?? []));
#pragma warning restore CS0618
        var guardedKey = Guid.Parse(guardedPicker["contentKey"]!.ToString());
        var pickerUrl = $"/api/account-picker/{page.Key}/{guardedKey}";
        // Omitting appPageQuery hits InitializeAsync (Create = false) and must not bypass the locked picker.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(pickerUrl + "?s=Omitted")).StatusCode);
        // Record 1 has item = "Bearing" (locked) -> 403.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(pickerUrl + "?s=Omitted&appPageQuery=" + Uri.EscapeDataString("?id=1"))).StatusCode);
        // Record 2 has item = "Sprocket" (editable) -> 200.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(pickerUrl + "?s=Omitted&appPageQuery=" + Uri.EscapeDataString("?id=2"))).StatusCode);
    }

    [Fact]
    public async Task Group_scoping_hideUsername_and_invited_user_filtering_apply_to_search_lookup_and_save()
    {
        await using var site = await BlockSite.StartAsync();
        var staffMember = site.CreateMember("scoped.staff", "staff@example.invalid", "Scoped Staff");
        var guestMember = site.CreateMember("scoped.guest", "guest@example.invalid", "Scoped Guest");
        using var scope = site.CreateScope();
        var memberGroups = scope.ServiceProvider.GetRequiredService<IMemberGroupService>();
        var staffGroup = new Umbraco.Cms.Core.Models.MemberGroup { Name = "StaffPickers" };
        Assert.True((await memberGroups.CreateAsync(staffGroup)).Success);
#pragma warning disable CS0618
        scope.ServiceProvider.GetRequiredService<IMemberService>().AssignRole(staffMember.Id, staffGroup.Name!);
#pragma warning restore CS0618

        var users = scope.ServiceProvider.GetRequiredService<IUserService>();
        // Create 25 Invited users sorting before the active user to prove UserState.Invited does not truncate pagination.
        for (var i = 0; i < 25; i++)
        {
            var created = await users.CreateAsync(Umbraco.Cms.Core.Constants.Security.SuperUserKey, new Umbraco.Cms.Core.Models.UserCreateModel {
                UserName = $"scoped.inv{i:D2}", Email = $"inv{i:D2}@example.invalid", Name = $"Scoped Invited {i:D2}",
                Kind = Umbraco.Cms.Core.Models.Membership.UserKind.Default,
                UserGroupKeys = new HashSet<Guid> { Umbraco.Cms.Core.Constants.Security.EditorGroupKey },
            }, approveUser: false);
            Assert.True(created.Success);
            var invited = created.Result.CreatedUser!;
            invited.InvitedDate = DateTime.UtcNow;
#pragma warning disable CS0618
            users.Save(invited);
#pragma warning restore CS0618
            Assert.Equal(Umbraco.Cms.Core.Models.Membership.UserState.Invited, invited.UserState);
        }
        var editorUser = await site.CreateUserAsync("scoped.zzz.editor", "scoped.editor@example.invalid", "Scoped Editor");
        var writerCreated = await users.CreateAsync(Umbraco.Cms.Core.Constants.Security.SuperUserKey, new Umbraco.Cms.Core.Models.UserCreateModel {
            UserName = "scoped.zzz.writer", Email = "scoped.writer@example.invalid", Name = "Scoped Writer",
            Kind = Umbraco.Cms.Core.Models.Membership.UserKind.Default,
            UserGroupKeys = new HashSet<Guid> { Umbraco.Cms.Core.Constants.Security.WriterGroupKey },
        }, approveUser: true);
        Assert.True(writerCreated.Success);
        var writerUser = writerCreated.Result.CreatedUser!;

        var content = BlockPages.Empty();
        (Guid Form, Guid Picker) Add(params (string Alias, string Value)[] settings)
        {
            var picker = BlockPages.Add(content, UmbracoAccountPickerBlock.AliasName,
                [("identityField", "notes"), ("nameField", "item"), .. settings]);
            var form = BlockPages.FormBlock(content, "orders.lines", [picker,
                BlockPages.Add(content, "appText", ("field", "notes")), BlockPages.Add(content, "appText", ("field", "item"))], []);
            BlockPages.Layout(content).Add(form);
            return (Guid.Parse(form["contentKey"]!.ToString()), Guid.Parse(picker["contentKey"]!.ToString()));
        }

        var scopedMembers = Add(("accountType", "Members"), ("memberGroups", staffGroup.Key.ToString("D")), ("useMyDetails", "1"), ("hideUsername", "1"));
        var scopedUsersByAlias = Add(("accountType", "Backoffice Users"), ("userGroups", editorUser.Groups.Single().Alias), ("hideUsername", "1"));
        var scopedUsersByKey = Add(("accountType", "Backoffice Users"), ("userGroups", Umbraco.Cms.Core.Constants.Security.WriterGroupKey.ToString("D")));

        var contents = scope.ServiceProvider.GetRequiredService<IContentService>();
#pragma warning disable CS0618
        var page = contents.GetById(BlockSite.FormPageKey)!;
        page.SetValue(BlockSite.BodyAlias, content.ToJsonString());
        Assert.True(contents.Save(page).Success);
        Assert.True(contents.Publish(page, ["*"]).Success);
#pragma warning restore CS0618

        string Url(Guid picker) => $"/api/account-picker/{page.Key}/{picker}";
        using var staffClient = await site.SignInMemberAsync(staffMember);
        using var guestClient = await site.SignInMemberAsync(guestMember);

        // Scoped member search finds only the group member and hides their username.
        var memberSearch = await (await staffClient.GetAsync(Url(scopedMembers.Picker) + "?s=Scoped")).Content.ReadFromJsonAsync<JsonElement>();
        var foundMember = Assert.Single(memberSearch.GetProperty("items").EnumerateArray());
        Assert.Equal(staffMember.Key.ToString("D"), foundMember.GetProperty("key").GetString());
        Assert.Equal("Member", foundMember.GetProperty("detail").GetString());
        Assert.DoesNotContain("scoped.staff", foundMember.GetProperty("detail").GetString());

        // Direct lookup & Use my details enforce memberGroups too.
        Assert.Equal(HttpStatusCode.OK, (await staffClient.GetAsync(Url(scopedMembers.Picker) + "?own=1")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await guestClient.GetAsync(Url(scopedMembers.Picker) + "?own=1")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await staffClient.GetAsync(Url(scopedMembers.Picker) + "?key=" + guestMember.Key.ToString("D"))).StatusCode);

        // Form save rejects an out-of-group member key and accepts an in-group member key.
        var memberForm = new FormsClient(staffClient, "", page.Key, scopedMembers.Form);
        var row = await memberForm.LoadAsync("1");
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await memberForm.UpdateAsync("1", row.RecordChecksum, new { notes = guestMember.Key.ToString("D"), item = "Guest" })).Response.StatusCode);
        Assert.True((await memberForm.UpdateAsync("1", row.RecordChecksum, new { notes = staffMember.Key.ToString("D"), item = "Staff" })).IsSuccess);

        // Backoffice search skips the 25 Invited users, enforces userGroups by alias, and hides username when configured.
        var editorKey = "backoffice:" + editorUser.Key.ToString("D");
        var writerKey = "backoffice:" + writerUser.Key.ToString("D");
        var editorSearch = await (await staffClient.GetAsync(Url(scopedUsersByAlias.Picker) + "?s=scoped")).Content.ReadFromJsonAsync<JsonElement>();
        var foundEditor = Assert.Single(editorSearch.GetProperty("items").EnumerateArray());
        Assert.Equal(editorKey, foundEditor.GetProperty("key").GetString());
        Assert.Equal("Backoffice User", foundEditor.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await staffClient.GetAsync(Url(scopedUsersByAlias.Picker) + "?key=" + writerKey)).StatusCode);

        // Backoffice userGroups by GUID key keeps default username detail when hideUsername is not enabled.
        var writerSearch = await (await staffClient.GetAsync(Url(scopedUsersByKey.Picker) + "?s=scoped")).Content.ReadFromJsonAsync<JsonElement>();
        var foundWriter = Assert.Single(writerSearch.GetProperty("items").EnumerateArray());
        Assert.Equal(writerKey, foundWriter.GetProperty("key").GetString());
        Assert.Equal("Backoffice User · scoped.zzz.writer", foundWriter.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await staffClient.GetAsync(Url(scopedUsersByKey.Picker) + "?key=" + editorKey)).StatusCode);
    }
}
