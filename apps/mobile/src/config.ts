const configuredApiUrl = process.env.EXPO_PUBLIC_API_URL;

if (!configuredApiUrl) {
  throw new Error(
    'EXPO_PUBLIC_API_URL is required. Copy .env.example to .env.local and set a URL your device can reach.',
  );
}

const apiUrl = new URL(configuredApiUrl);
if (
  !['http:', 'https:'].includes(apiUrl.protocol) ||
  apiUrl.username || apiUrl.password || apiUrl.search || apiUrl.hash
) {
  throw new Error('EXPO_PUBLIC_API_URL must be an HTTP(S) base URL without credentials, a query or a fragment.');
}

export const config = {
  apiBaseUrl: apiUrl.toString().replace(/\/+$/, ''),
} as const;
