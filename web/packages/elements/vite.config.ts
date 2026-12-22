// The windows' bundle: one ES module with Lit and @vetoable/client inside, usable by one <script type="module"> tag.
// MapVetoableUi() (E5) serves this file as /vetoable/ui/vetoable-elements.js.
import { fileURLToPath } from 'node:url';
import { defineConfig } from 'vite';

export default defineConfig({
  resolve: { alias: { '@vetoable/client': fileURLToPath(new URL('../client/src/index.ts', import.meta.url)) } },
  build: {
    target: 'es2022',
    outDir: 'dist',
    emptyOutDir: true,
    sourcemap: true,
    // Vite's build.minify does not reach a library build in ES format; the bundler's own option does.
    rolldownOptions: { output: { minify: true } },
    lib: { entry: fileURLToPath(new URL('./src/index.ts', import.meta.url)), formats: ['es'], fileName: () => 'vetoable-elements.js' },
  },
});
