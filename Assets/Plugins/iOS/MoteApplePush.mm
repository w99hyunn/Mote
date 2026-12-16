#import <UIKit/UIKit.h>
#import <UserNotifications/UserNotifications.h>
#if MOTE_FIREBASE_PUSH
@import FirebaseCore;
@import FirebaseMessaging;
#import "PluginBase/AppDelegateListener.h"
#endif

typedef void (*TokenCallback)(int generation, const char *token);

// Install before the first notification response, including a cold launch.
@interface MoteNotificationTap : NSObject <UNUserNotificationCenterDelegate>
@property(nonatomic, weak) id<UNUserNotificationCenterDelegate> previous;
@end

static MoteNotificationTap *tapListener;
static NSString *pendingTap;

@implementation MoteNotificationTap
+ (void)load {
    [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(launch:)
        name:UIApplicationDidFinishLaunchingNotification object:nil];
}
+ (void)launch:(NSNotification *)notification {
    UNUserNotificationCenter *center = UNUserNotificationCenter.currentNotificationCenter;
    tapListener = [MoteNotificationTap new];
    tapListener.previous = center.delegate;
    center.delegate = tapListener;
}
- (BOOL)respondsToSelector:(SEL)selector {
    return [super respondsToSelector:selector] || [self.previous respondsToSelector:selector];
}
- (id)forwardingTargetForSelector:(SEL)selector {
    return [self.previous respondsToSelector:selector] ? self.previous : [super forwardingTargetForSelector:selector];
}
- (void)userNotificationCenter:(UNUserNotificationCenter *)center
        didReceiveNotificationResponse:(UNNotificationResponse *)response
        withCompletionHandler:(void (^)(void))completion {
    NSDictionary *info = response.notification.request.content.userInfo;
    if ([response.actionIdentifier isEqualToString:UNNotificationDefaultActionIdentifier] &&
        [info[@"player"] isKindOfClass:NSString.class] && [info[@"kind"] isKindOfClass:NSString.class]) {
        NSMutableDictionary *target = [NSMutableDictionary dictionary];
        for (NSString *key in @[@"player", @"kind", @"peer", @"seq"])
            if ([info[key] isKindOfClass:NSString.class]) target[key] = info[key];
        NSData *data = [NSJSONSerialization dataWithJSONObject:target options:0 error:nil];
        @synchronized (MoteNotificationTap.class) {
            pendingTap = [[NSString alloc] initWithData:data encoding:NSUTF8StringEncoding];
        }
    }
    id<UNUserNotificationCenterDelegate> previous = self.previous;
    if ([previous respondsToSelector:_cmd])
        [previous userNotificationCenter:center didReceiveNotificationResponse:response withCompletionHandler:completion];
    else completion();
}
@end

extern "C" char *MoteAppleTakePushTap() {
    @synchronized (MoteNotificationTap.class) {
        if (!pendingTap) return nullptr;
        char *result = strdup(pendingTap.UTF8String);
        pendingTap = nil;
        return result;
    }
}

#if MOTE_FIREBASE_PUSH
static TokenCallback callback;
static int activeGeneration;
static id registrationObserver;
static void fetchToken(int generation) {
    if (!FIRMessaging.messaging.APNSToken) return;
    [FIRMessaging.messaging tokenWithCompletion:^(NSString *token, NSError *error) {
        dispatch_async(dispatch_get_main_queue(), ^{
            if (activeGeneration == generation && callback && token.length)
                callback(generation, token.UTF8String);
        });
    }];
}
#endif

extern "C" void MoteApplePushRequestPermission() {
#if MOTE_FIREBASE_PUSH
    UNUserNotificationCenter *center = UNUserNotificationCenter.currentNotificationCenter;
    [center getNotificationSettingsWithCompletionHandler:^(UNNotificationSettings *settings) {
        if (settings.authorizationStatus != UNAuthorizationStatusNotDetermined) return;
        [center requestAuthorizationWithOptions:UNAuthorizationOptionAlert | UNAuthorizationOptionSound
            completionHandler:^(BOOL granted, NSError *error) {
                dispatch_async(dispatch_get_main_queue(), ^{
                    if (granted && callback) [UIApplication.sharedApplication registerForRemoteNotifications];
                });
            }];
    }];
#endif
}

extern "C" void MoteApplePushRegister(int generation, TokenCallback result) {
#if MOTE_FIREBASE_PUSH
    activeGeneration = generation;
    callback = result;
    if (!FIRApp.defaultApp) [FIRApp configure];
    if (!registrationObserver) {
        registrationObserver = [NSNotificationCenter.defaultCenter
            addObserverForName:kUnityDidRegisterForRemoteNotificationsWithDeviceToken object:nil
            queue:NSOperationQueue.mainQueue usingBlock:^(NSNotification *notification) {
                NSData *token = (NSData *)notification.userInfo;
                if (!callback || ![token isKindOfClass:NSData.class]) return;
                FIRMessaging.messaging.APNSToken = token;
                fetchToken(activeGeneration);
            }];
    }
    [UNUserNotificationCenter.currentNotificationCenter getNotificationSettingsWithCompletionHandler:^(UNNotificationSettings *settings) {
        dispatch_async(dispatch_get_main_queue(), ^{
            if (generation != activeGeneration || !callback) return;
            if (settings.authorizationStatus != UNAuthorizationStatusAuthorized && settings.authorizationStatus != UNAuthorizationStatusProvisional) {
                callback(generation, "");
                return;
            }
            [UIApplication.sharedApplication registerForRemoteNotifications];
            fetchToken(generation);
        });
    }];
#endif
}

extern "C" void MoteApplePushLogout() {
#if MOTE_FIREBASE_PUSH
    callback = nullptr;
    ++activeGeneration;
    [UIApplication.sharedApplication unregisterForRemoteNotifications];
    [UNUserNotificationCenter.currentNotificationCenter removeAllDeliveredNotifications];
    if (FIRApp.defaultApp) [FIRMessaging.messaging deleteTokenWithCompletion:nil];
#endif
}
