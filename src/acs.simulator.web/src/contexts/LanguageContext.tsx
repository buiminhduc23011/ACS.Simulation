import React, { createContext, useCallback, useContext, useEffect, useState } from 'react';
import { translate, type AppLang, type TranslationKey } from '../i18n/translations';

interface LanguageContextType {
  lang: AppLang;
  setLang: (lang: AppLang) => void;
  t: (key: TranslationKey, params?: Record<string, string | number>) => string;
}

const STORAGE_KEY = 'appLang';

function initialLang(): AppLang {
  try {
    const saved = localStorage.getItem(STORAGE_KEY);
    if (saved === 'vi' || saved === 'ja' || saved === 'en') return saved;
  } catch { /* storage unavailable */ }
  return 'en';
}

export const LanguageContext = createContext<LanguageContextType>({
  lang: 'en',
  setLang: () => {},
  t: (key) => translate('en', key),
});

export const LanguageProvider: React.FC<{ children: React.ReactNode }> = ({ children }) => {
  const [lang, setLangState] = useState<AppLang>(initialLang);

  const setLang = useCallback((next: AppLang) => {
    setLangState(next);
    try { localStorage.setItem(STORAGE_KEY, next); } catch { /* ignore */ }
  }, []);

  useEffect(() => {
    document.documentElement.lang = lang === 'ja' ? 'ja' : lang === 'vi' ? 'vi' : 'en';
  }, [lang]);

  const t = useCallback(
    (key: TranslationKey, params?: Record<string, string | number>) => translate(lang, key, params),
    [lang],
  );

  return <LanguageContext.Provider value={{ lang, setLang, t }}>{children}</LanguageContext.Provider>;
};

export const useLanguage = () => useContext(LanguageContext);
