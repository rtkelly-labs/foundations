import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
[% if use_design_system %]import tailwindcss from '@tailwindcss/vite';
[% endif %]
export default defineConfig({
  plugins: [react()[% if use_design_system %], tailwindcss()[% endif %]],
});
