package com.openframe.mote;

import android.app.*;
import android.content.*;
import android.content.pm.PackageManager;
import android.os.Build;
import androidx.annotation.Keep;
import com.google.firebase.FirebaseApp;
import com.google.firebase.messaging.FirebaseMessaging;
import com.google.firebase.messaging.FirebaseMessagingService;
import com.google.firebase.messaging.RemoteMessage;

@Keep
public final class MotePush extends FirebaseMessagingService {
    @Keep public interface TokenResult { void complete(String token); }

    public static void account(Activity activity, String player) {
        android.content.SharedPreferences prefs = activity.getSharedPreferences("mote.push", MODE_PRIVATE);
        if (!player.equals(prefs.getString("player", ""))) {
            prefs.edit().putString("player", player).commit();
            activity.getSystemService(NotificationManager.class).cancelAll();
        }
    }

    public static void options(Activity activity, int options) {
        activity.getSharedPreferences("mote.push", MODE_PRIVATE).edit().putInt("options", options).apply();
        activity.getSystemService(NotificationManager.class).cancelAll();
    }

    public static void register(Activity activity, TokenResult callback) {
        if (!activity.getSystemService(NotificationManager.class).areNotificationsEnabled()) {
            callback.complete("");
            return;
        }
        if (FirebaseApp.initializeApp(activity) == null) { callback.complete(""); return; }
        channels(activity);
        FirebaseMessaging.getInstance().getToken().addOnCompleteListener(task ->
            callback.complete(task.isSuccessful() ? task.getResult() : ""));
    }

    public static void revoke(Activity activity) {
        if (FirebaseApp.initializeApp(activity) != null)
            FirebaseMessaging.getInstance().deleteToken();
    }

    private static void channels(Context context) {
        NotificationManager manager = context.getSystemService(NotificationManager.class);
        manager.createNotificationChannel(new NotificationChannel("message", "대화", NotificationManager.IMPORTANCE_HIGH));
        manager.createNotificationChannel(new NotificationChannel("note", "방명록", NotificationManager.IMPORTANCE_DEFAULT));
        manager.createNotificationChannel(new NotificationChannel("request", "친구 요청", NotificationManager.IMPORTANCE_DEFAULT));
    }

    @Override public void onMessageReceived(RemoteMessage msg) {
        String player = getSharedPreferences("mote.push", MODE_PRIVATE).getString("player", "");
        if (player.isEmpty() || !player.equals(msg.getData().get("player"))) return;
        int options = getSharedPreferences("mote.push", MODE_PRIVATE).getInt("options", 7);
        if ((options & 1) == 0) return;
        String title = "Mote";
        String kind = msg.getData().get("kind");
        int mute = "message".equals(kind) ? 8 : "request".equals(kind) ? 16 : 32;
        if ((options & mute) != 0) return;
        String body;
        if ("request".equals(kind)) body = "새 친구 요청이 왔어요.";
        else if ("message".equals(kind)) body = "새 메시지가 왔어요.";
        else if ("note".equals(kind)) body = "방명록에 새 글이 남겨졌어요.";
        else return;
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission("android.permission.POST_NOTIFICATIONS")
                != PackageManager.PERMISSION_GRANTED) return;
        String localizedBody = msg.getData().get("body");
        if (localizedBody != null) body = localizedBody;
        if ("message".equals(kind)) {
            String sender = msg.getData().get("sender");
            String preview = msg.getData().get("preview");
            if ((options & 2) != 0 && sender != null) title = sender;
            if ((options & 4) != 0 && preview != null) body = preview;
        }
        channels(this);
        Intent launch = getPackageManager().getLaunchIntentForPackage(getPackageName());
        if (launch == null) return;
        launch.addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP | Intent.FLAG_ACTIVITY_SINGLE_TOP);
        launch.setAction("com.openframe.mote.PUSH." + msg.getData().get("event"));
        org.json.JSONObject target = new org.json.JSONObject();
        try {
            for (String key : new String[] {"player", "kind", "peer", "seq"})
                target.put(key, msg.getData().get(key));
        } catch (org.json.JSONException ignored) { return; }
        launch.putExtra("mote.tap", target.toString());
        PendingIntent tap = PendingIntent.getActivity(this, 0, launch,
            PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT);
        Notification notice = new Notification.Builder(this, kind)
            .setSmallIcon(getResources().getIdentifier("mote_notification_symbol", "drawable", getPackageName())).setContentTitle(title)
            .setVisibility(Notification.VISIBILITY_PRIVATE)
            .setContentText(body)
            .setContentIntent(tap).setAutoCancel(true).setOnlyAlertOnce(true).build();
        getSystemService(NotificationManager.class).notify(msg.getData().get("event"), 1, notice);
    }
}
