import { contextBridge } from 'electron';

contextBridge.exposeInMainWorld('caseSnapDesktop', {
  isDesktop: true,
  platform: process.platform,
});
