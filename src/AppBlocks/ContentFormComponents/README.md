# Content blocks

The blocks that carry content rather than data: **Rich text** (`appRichText`), **HTML** (`appHtml`), **CSS** (`appCss`) and **JavaScript** (`appScript`), with their editor data types. Rich text and HTML render where they sit; CSS and JavaScript render once for the whole page, in its head and at the end of its body. A form renders them where they were saved.

`AurorisNet.Umbraco.AppBlocks` installs this package. The Forms container's grid offers Rich text; a site that trusts its editors with raw markup allows the other three in its own grids.
