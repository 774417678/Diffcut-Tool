package io.diffcut.mobile;

import android.app.Activity;
import android.net.Uri;
import android.util.Log;
import org.mozilla.geckoview.*;

final class EmbeddedEngine {
    private static GeckoRuntime runtime;
    final GeckoView view;
    private final GeckoSession session;

    EmbeddedEngine(Activity activity,GameOrigin server,Runnable failed) {
        if(runtime==null) {
            GeckoRuntimeSettings settings=new GeckoRuntimeSettings.Builder()
                .javaScriptEnabled(true).consoleOutput(BuildConfig.DEBUG).build();
            runtime=GeckoRuntime.create(activity.getApplicationContext(),settings);
        }
        view=new GeckoView(activity);
        view.setOverScrollMode(android.view.View.OVER_SCROLL_NEVER);
        session=new GeckoSession(new GeckoSessionSettings.Builder()
            .viewportMode(GeckoSessionSettings.VIEWPORT_MODE_DESKTOP).build());
        session.setNavigationDelegate(new GeckoSession.NavigationDelegate() {
            @Override public GeckoResult<AllowOrDeny> onLoadRequest(GeckoSession s,LoadRequest request) {
                Uri u=Uri.parse(request.uri);
                boolean local="http".equals(u.getScheme()) && server.origin.equals("http://"+u.getEncodedAuthority());
                return GeckoResult.fromValue(local?AllowOrDeny.ALLOW:AllowOrDeny.DENY);
            }
            @Override public GeckoResult<AllowOrDeny> onSubframeLoadRequest(GeckoSession s,LoadRequest request) {
                return GeckoResult.fromValue(AllowOrDeny.DENY);
            }
        });
        session.setPermissionDelegate(new GeckoSession.PermissionDelegate() {
            @Override public GeckoResult<Integer> onContentPermissionRequest(GeckoSession s,ContentPermission p) {
                boolean play=p.permission==PERMISSION_AUTOPLAY_AUDIBLE || p.permission==PERMISSION_AUTOPLAY_INAUDIBLE;
                return GeckoResult.fromValue(play?ContentPermission.VALUE_ALLOW:ContentPermission.VALUE_DENY);
            }
        });
        session.setPromptDelegate(new GeckoSession.PromptDelegate() {
            @Override public GeckoResult<PromptResponse> onAlertPrompt(GeckoSession sess,AlertPrompt alert) {
                Log.i("Diffcut","Game alert");
                return GeckoResult.fromValue(alert.dismiss());
            }
        });
        session.setContentDelegate(new GeckoSession.ContentDelegate(){
            @Override public void onCrash(GeckoSession s) {Log.e("Diffcut","Gecko content process crashed"); failed.run();}
            @Override public void onKill(GeckoSession s) {Log.e("Diffcut","Gecko content process killed"); failed.run();}
        });
        session.setProgressDelegate(new GeckoSession.ProgressDelegate() {
            @Override public void onPageStop(GeckoSession s,boolean ok) {
                Log.i("Diffcut","Gecko page ready="+ok);
            }
        });
        try {
            session.open(runtime);
            view.setSession(session);
        } catch(RuntimeException | LinkageError e) {
            if(session.isOpen()) session.close();
            throw e;
        }
        Log.i("Diffcut","Embedded GeckoView 162.0 arm64");
    }
    void load(String uri) { session.loadUri(uri); }
    void active(boolean value) { session.setActive(value); }
    void close() {
        view.releaseSession();
        session.close();
    }
}
