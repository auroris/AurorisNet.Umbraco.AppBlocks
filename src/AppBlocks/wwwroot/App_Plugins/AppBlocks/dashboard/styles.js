import { css } from "@umbraco-cms/backoffice/external/lit";

export const dashboardStyles = css`
        :host { display:block; height:100%; min-height:0; color:var(--uui-color-text); container-type:inline-size; }
        * { box-sizing:border-box; }
        h2 { margin:0 0 10px; font-size:18px; } h3 { margin:0 0 8px; }
        p { margin:4px 0 16px; line-height:1.6; color:var(--uui-color-text-alt); } .eyebrow { font-size:12px; font-weight:700; color:var(--uui-color-text-alt); margin:0 0 10px; }
        .intro { display:flex; align-items:center; justify-content:space-between; gap:16px; margin-bottom:var(--uui-size-space-5); }
        .intro p { margin:0; } .intro uui-button { flex-shrink:0; }
        button { border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius); padding:9px 15px; background:var(--uui-color-surface); color:inherit; cursor:pointer; font:inherit; }
        button:hover { border-color:var(--uui-color-interactive); background:var(--uui-color-surface-emphasis); }
        button.primary { background:var(--uui-color-interactive); border-color:var(--uui-color-interactive); color:var(--uui-color-interactive-contrast); }
        button.primary:hover { background:var(--uui-color-interactive-emphasis); }
        button:disabled { opacity:.6; cursor:wait; } :focus-visible { outline:2px solid var(--uui-color-focus); outline-offset:3px; }
        a { color:var(--uui-color-interactive); } .toolbar { display:flex; align-items:center; justify-content:space-between; flex-wrap:wrap; gap:16px; margin-bottom:20px; }
        input, select, textarea { width:100%; border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius); background:var(--uui-color-surface); color:inherit; padding:10px; font:inherit; }
        .search { max-width:300px; } table { width:100%; border-collapse:collapse; } th { text-align:left; font-size:12px; color:var(--uui-color-text-alt); font-weight:600; }
        th, td { padding:14px 10px; border-bottom:1px solid var(--uui-color-border); } td:first-child { padding-left:0; } .table { overflow:auto; }
        td small { display:block; color:var(--uui-color-text-alt); margin-top:5px; } td small.problem { color:var(--uui-color-danger); } .badge { font-size:11px; border-radius:var(--uui-border-radius); padding:4px 8px; background:var(--uui-color-surface-alt); color:var(--uui-color-text); white-space:nowrap; }
        .empty { text-align:center; padding:48px 20px; max-width:600px; margin:auto; } .empty p { margin-bottom:24px; }
        .error, .notice { padding:14px 18px; border-left:3px solid; background:var(--uui-color-surface); margin-bottom:18px; line-height:1.5; } .error { color:var(--uui-color-danger); } .notice { color:var(--uui-color-positive); }
        .form { max-width:680px; } label { display:block; margin:18px 0 6px; font-weight:600; } .hint { margin-top:6px; font-size:12px; }
        .actions { display:flex; flex-wrap:wrap; gap:10px; margin-top:22px; } pre { overflow:auto; padding:24px; background:#202331; color:#e6e8f0; border-radius:8px; font:12px/1.65 ui-monospace,monospace; tab-size:4; max-height:65vh; }
        .setup { display:grid; gap:var(--uui-size-space-5); } .setup-facts { display:grid; grid-template-columns:max-content 1fr; gap:6px 16px; margin:0 0 16px; } .setup-facts dt { font-weight:600; } .setup-facts dd { margin:0; }
        .setup .table { margin-bottom:16px; } .setup summary { cursor:pointer; font-weight:600; margin-bottom:12px; } .setup pre { margin:8px 0 0; padding:16px; } .setup h3 { margin-top:20px; } .setup .actions { margin-top:10px; }
        .badge.ready { background:var(--uui-color-positive); color:var(--uui-color-positive-contrast); } .badge.action, .badge.unsupported, .badge.unreachable { background:var(--uui-color-warning); color:var(--uui-color-warning-contrast); }
        .steps { display:grid; gap:20px; max-width:800px; } .steps article { display:grid; grid-template-columns:30px 1fr; gap:15px; } .step { width:28px; height:28px; display:grid; place-items:center; border-radius:50%; background:var(--uui-color-surface-alt); color:var(--uui-color-text); }
    `;
