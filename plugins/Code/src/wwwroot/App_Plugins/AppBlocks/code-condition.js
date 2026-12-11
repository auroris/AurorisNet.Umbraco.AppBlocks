import { UmbConditionBase } from "@umbraco-cms/backoffice/extension-registry";
import { UMB_AUTH_CONTEXT } from "@umbraco-cms/backoffice/auth";
import { appBlocksRequest } from "./api.js";

// The server checks current membership in Umbraco’s Administrators group on every request.
export default class CodeEditorCondition extends UmbConditionBase {
    constructor(host, args) {
        super(host, args);
        this.consumeContext(UMB_AUTH_CONTEXT, async auth => {
            this.permitted = false;
            if (!auth) return;
            try { this.permitted = (await appBlocksRequest("code/access")).allowed; }
            catch { this.permitted = false; }
        });
    }
}
