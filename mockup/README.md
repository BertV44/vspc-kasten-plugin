# Mockup

A static picture of the Kasten K10 plugin page in VSPC 9.4, to show what the plugin looks like before
it is installed. Illustrative data, hand-drawn layout: it does not use the VSPC UI kit and is not a
screenshot of VSPC. The real page is `src/UI`.

Open `index.html` in a browser. `index.html#details` shows the details panel of a cluster and
`index.html#add` the Add cluster dialog.

| File | View |
|---|---|
| `clusters.png` | The Clusters page: health, reasons, Kasten version, policies, actions of the last 24 hours, token |
| `details.png` | The details panel of a Critical cluster: reasons, report, failed actions, policies |
| `add.png` | The Add cluster dialog of the Portal Administrator |

The captures were made with headless Chrome at 1440 x 900:

```bash
"/Applications/Google Chrome.app/Contents/MacOS/Google Chrome" --headless=new --hide-scrollbars --window-size=1440,900 --screenshot="$PWD/clusters.png" "file://$PWD/index.html#clusters"
```
