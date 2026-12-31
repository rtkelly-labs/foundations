[% if ts_archetype == 'ts-lib' %]import { createBaseConfig } from '@umbound/foundations-ts/eslint';

export default createBaseConfig();
[% else %]import { createReactConfig } from '@umbound/foundations-ts/eslint/react';

export default createReactConfig();
[% endif %]
