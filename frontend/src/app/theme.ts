import type { ThemeConfig } from 'antd';

/**
 * The DentalLab design tokens: a calm, clinical palette on Ant Design's defaults.
 * Fonts come from Ant Design's system font stack (no font files, nothing remote).
 */
export const theme: ThemeConfig = {
  token: {
    colorPrimary: '#0e6b7a',
    colorInfo: '#0e6b7a',
    colorBgLayout: '#f4f6f8',
    borderRadius: 6,
  },
  components: {
    Layout: {
      headerBg: '#ffffff',
      siderBg: '#ffffff',
      headerHeight: 56,
      headerPadding: '0 16px',
    },
  },
};
