import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { html, css, nothing, repeat } from "@umbraco-cms/backoffice/external/lit";
import { UmbTextStyles } from "@umbraco-cms/backoffice/style";
import { UmbWorkspaceEditorContext, UMB_WORKSPACE_VIEW_PATH_PATTERN } from "@umbraco-cms/backoffice/workspace";
import { createExtensionElement } from "@umbraco-cms/backoffice/extension-api";
import "@umbraco-cms/backoffice/components";

/**
 * Renders workspaceView extensions as flush-left top-header menu items (matching Umbraco Settings'
 * Welcome / Examine Management header bar) instead of a redundant page title bar and footer.
 */
export default class AppBlocksWorkspaceViewsElement extends UmbLitElement {
    static properties = {
        _views: { state: true },
        _routes: { state: true },
        _routerPath: { state: true },
        _activePath: { state: true },
        _hintMap: { state: true },
    };

    static styles = [
        UmbTextStyles,
        css`
            :host {
                display: block;
                width: 100%;
                height: 100%;
            }
            #router-slot {
                display: flex;
                flex-direction: column;
                height: 100%;
            }
            uui-tab-group {
                height: 100%;
            }
            umb-badge {
                top: var(--uui-size-2);
                right: calc(var(--uui-size-2) * -1);
            }
        `,
    ];

    #editorContext = new UmbWorkspaceEditorContext(this);
    #hintObservers = [];
    #providedView;

    constructor() {
        super();
        this._views = [];
        this._routes = [];
        this._routerPath = "";
        this._activePath = "";
        this._hintMap = new Map();
        this.observe(
            this.#editorContext.views,
            views => {
                this._views = views;
                this.#observeHints();
                this.#createRoutes();
            },
            null
        );
    }

    #observeHints() {
        this.#hintObservers.forEach(observer => observer.destroy());
        this._hintMap = new Map();
        this.#hintObservers = this._views.map((view, index) =>
            this.observe(
                view.firstHintOfVariant,
                hint => {
                    if (hint) this._hintMap.set(view.manifest.alias, hint);
                    else this._hintMap.delete(view.manifest.alias);
                    this.requestUpdate("_hintMap");
                },
                `umbObserveState_${index}`
            )
        );
    }

    #createRoutes() {
        const routes = [];
        if (this._views.length > 0) {
            for (const view of this._views) {
                const manifest = view.manifest;
                const path = UMB_WORKSPACE_VIEW_PATH_PATTERN.generateLocal({ viewPathname: manifest.meta.pathname });
                routes.push({
                    unique: manifest.alias,
                    path,
                    component: () => createExtensionElement(manifest),
                    setup: component => {
                        if (this.#providedView !== view) this.#providedView?.unprovide();
                        if (component) {
                            this.#providedView = view;
                            view.provideAt(component);
                            component.manifest = manifest;
                        }
                    },
                });
            }
            routes.push({ ...routes[0], unique: routes[0].path, path: "" });
        }
        routes.push({
            path: "**",
            component: async () => (await import("@umbraco-cms/backoffice/router")).UmbRouteNotFoundElement,
        });
        this._routes = routes;
    }

    render() {
        if (!this._routes.length) return nothing;
        return html`
            <umb-body-layout main-no-padding>
                ${this._views.length > 0
                    ? html`
                          <uui-tab-group slot="header" data-mark="workspace:view-links">
                              ${repeat(
                                  this._views,
                                  view => view.manifest.alias,
                                  (view, index) => {
                                      const manifest = view.manifest;
                                      const label = manifest.meta.label ? this.localize.string(manifest.meta.label) : manifest.name;
                                      const hint = this._hintMap.get(manifest.alias);
                                      const path = `view/${manifest.meta.pathname}`;
                                      const active = path === this._activePath || (index === 0 && this._activePath === "");
                                      return html`
                                          <uui-tab
                                              href="${this._routerPath}/${path}"
                                              label=${label}
                                              ?active=${active}
                                              data-mark="workspace:view-link:${manifest.alias}">
                                              ${label}
                                              ${hint && !active
                                                  ? html`<umb-badge slot="extra" .color=${hint.color ?? "default"} ?attention=${hint.color === "invalid"}>${hint.text}</umb-badge>`
                                                  : nothing}
                                          </uui-tab>
                                      `;
                                  }
                              )}
                          </uui-tab-group>
                      `
                    : nothing}
                <umb-router-slot
                    inherit-addendum
                    id="router-slot"
                    .routes=${this._routes}
                    @init=${event => {
                        this._routerPath = event.target.absoluteRouterPath;
                    }}
                    @change=${event => {
                        this._activePath = event.target.localActiveViewPath;
                    }}>
                    <umb-view-loader></umb-view-loader>
                </umb-router-slot>
            </umb-body-layout>
        `;
    }
}

customElements.define("appblocks-workspace-views", AppBlocksWorkspaceViewsElement);
