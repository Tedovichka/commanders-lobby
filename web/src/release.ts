// The release that the screens of the lobby name, as make-kits.sh builds the lobby: RELEASE, the stage of the project
// (Beta), and KIT_VERSION, the number of the kit (v186). A build without them, as a developer's, names itself dev.
declare const __RELEASE__: string;
declare const __KIT_VERSION__: string;

export const RELEASE_NAME = [__RELEASE__, __KIT_VERSION__].filter((part) => part !== '').join(' ') || 'dev';
