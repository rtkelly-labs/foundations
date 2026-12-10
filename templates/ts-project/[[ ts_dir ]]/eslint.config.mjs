[% if ts_archetype == 'ts-lib' %]import { createBaseConfig } from '@rtkelly-labs/foundations-ts/eslint';

export default createBaseConfig();
[% else %]import { createReactConfig } from '@rtkelly-labs/foundations-ts/eslint/react';

export default createReactConfig();
[% endif %]
