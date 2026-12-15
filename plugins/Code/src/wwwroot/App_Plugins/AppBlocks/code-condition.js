import { UmbConditionBase } from "@umbraco-cms/backoffice/extension-registry";
import { UMB_AUTH_CONTEXT } from "@umbraco-cms/backoffice/auth";
import { isAdministrator } from "./api.js";

// The server checks current AppBlocks administrator membership on every request.
export default class CodeEditorCondition extends UmbConditionBase {
    constructor(host, args) {
        super(host, args);
        this.consumeContext(UMB_AUTH_CONTEXT, async auth => {
            this.permitted = false;
            if (!auth) return;
            this.permitted = await isAdministrator();
        });
    }
}
