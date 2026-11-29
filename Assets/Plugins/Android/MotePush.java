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

    public static void register(Activity activity, TokenResult callback) {
        if (FirebaseApp.initializeApp(activity) == null) { callback.complete(""); return; }
        channels(activity);
        FirebaseMessaging.getInstance().getToken().addOnCompleteListener(task ->
            callback.complete(task.isSuccessful() ? task.getResult() : ""));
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
        String kind = msg.getData().get("kind");
        String body;
        if ("request".equals(kind)) body = "새 친구 요청이 왔어요.";
        else if ("message".equals(kind)) body = "새 메시지가 왔어요.";
        else if ("note".equals(kind)) body = "방명록에 새 글이 남겨졌어요.";
        else return;
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission("android.permission.POST_NOTIFICATIONS")
                != PackageManager.PERMISSION_GRANTED) return;
        channels(this);
        Intent launch = getPackageManager().getLaunchIntentForPackage(getPackageName());
        if (launch == null) return;
        PendingIntent tap = PendingIntent.getActivity(this, 0, launch,
            PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT);
        Notification notice = new Notification.Builder(this, kind)
            .setSmallIcon(android.R.drawable.ic_dialog_email).setContentTitle("Mote")
            .setContentText(body)
            .setContentIntent(tap).setAutoCancel(true).setOnlyAlertOnce(true).build();
        getSystemService(NotificationManager.class).notify(msg.getData().get("event"), 1, notice);
    }
}