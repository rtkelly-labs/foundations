export default {
  plugins: {
[% if use_design_system %]    '@tailwindcss/postcss': {},
[% endif %]  },
};
