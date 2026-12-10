// Vite bundles our browser modules (Monaco + its web workers + our interop code) into wwwroot/dist/.
// It is run by the BuildFrontend target in DevTools.UI.csproj on every `dotnet build`; you rarely run it
// by hand. Blazor then serves the files as /_content/devtools-ui/dist/<name>.js.
import { defineConfig } from 'vite';

export default defineConfig({
  // Relative base: worker and CSS URLs are resolved from import.meta.url, so the bundle works wherever
  // it is served from (/_content/devtools-ui/dist/ today).
  base: './',
  publicDir: false,
  build: {
    outDir: 'wwwroot/dist',
    emptyOutDir: true,
    target: 'es2022',
    // No source maps: they are ~50 MB for Monaco and would ship inside the installer.
    sourcemap: false,
    // One CSS file (dist/codeEditor.css) instead of one per chunk; codeEditor.js links it.
    cssCodeSplit: false,
    // Monaco is big by nature (~4 MB unminified core); it loads lazily, only on pages with an editor.
    chunkSizeWarningLimit: 5000,
    rolldownOptions: {
      // One entry per JS module that Blazor imports with IJSRuntime.InvokeAsync("import", ...).
      input: {
        codeEditor: 'Scripts/codeEditor.js',
        // The Mermaid Editor (v1.9.0): mermaid.js 11 + jsPDF + our interop, loaded only on that page. mermaid splits
        // each diagram type into its own chunk, loaded when a diagram of that type is first rendered.
        'mermaid-interop': 'Scripts/mermaid-interop.js',
      },
      // An ES-module library build: keep the entry exports instead of tree-shaking them away.
      preserveEntrySignatures: 'exports-only',
      output: {
        format: 'es',
        // Stable entry names so C# can reference "dist/codeEditor.js"; hashed names for everything else.
        entryFileNames: '[name].js',
        chunkFileNames: 'chunks/[name]-[hash].js',
        assetFileNames: (asset) => (asset.names?.[0]?.endsWith('.css') ? 'codeEditor.css' : 'assets/[name]-[hash][extname]'),
      },
    },
  },
  worker: {
    format: 'es',
  },
});
