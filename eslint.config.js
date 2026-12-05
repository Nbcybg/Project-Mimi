import tseslint from 'typescript-eslint';

// Lint the source we own, not generated/vendor output. Non-type-checked rules keep this
// fast and in step with `npm run typecheck` (which only covers three packages).
export default tseslint.config(
  {
    ignores: [
      '**/node_modules/**',
      'dist/**',
      '_old/**',
      'founder/**',
      '**/target/**',
      '**/obj/**',
      '**/bin/**',
      'apps/tauri/src-tauri/gen/**',
      'apps/tauri/src-tauri/agent-staging/**',
      'packages/ui/vendor/**',
    ],
  },
  ...tseslint.configs.recommended,
  {
    rules: {
      // The codebase uses `any` deliberately at tool/schema boundaries; typecheck covers the rest.
      '@typescript-eslint/no-explicit-any': 'off',
      '@typescript-eslint/no-empty-object-type': 'off',
      // Old browser-facing JS and tests keep unused bindings; report them, don't break CI over them.
      '@typescript-eslint/no-unused-vars': ['warn', { argsIgnorePattern: '^_', varsIgnorePattern: '^_' }],
      // Some expressions are written for their side effects (assertions, short-circuit calls).
      '@typescript-eslint/no-unused-expressions': 'off',
      'prefer-const': 'off',
      'no-var': 'off',
    },
  },
  {
    // The desktop app and Electron preloads are CommonJS by design.
    files: ['**/*.cjs'],
    rules: { '@typescript-eslint/no-require-imports': 'off' },
  },
);
