#import <UIKit/UIKit.h>
extern "C" UIViewController *UnityGetGLViewController(void);

extern "C" int MoteSharePlanet(const char *file, int story, const char *appId)
{
    NSURL *fileURL = [NSURL fileURLWithPath:[NSString stringWithUTF8String:file]];
    UIApplication *app = UIApplication.sharedApplication;
    if (story) {
        NSString *source = [NSString stringWithUTF8String:appId];
        NSURL *url = [NSURL URLWithString:[@"instagram-stories://share?source_application=" stringByAppendingString:source]];
        if (![app canOpenURL:url]) return 0;
        NSData *image = [NSData dataWithContentsOfURL:fileURL];
        if (!image) return 0;
        [UIPasteboard.generalPasteboard setItems:@[@{@"com.instagram.sharedSticker.backgroundImage":image}]
            options:@{UIPasteboardOptionLocalOnly:@YES, UIPasteboardOptionExpirationDate:[NSDate dateWithTimeIntervalSinceNow:300]}];
        [app openURL:url options:@{} completionHandler:nil];
        return 1;
    }
    UIViewController *host = UnityGetGLViewController();
    while (host.presentedViewController) host = host.presentedViewController;
    if (!host.view.window) return 0;
    UIActivityViewController *sheet = [[UIActivityViewController alloc] initWithActivityItems:@[fileURL] applicationActivities:nil];
    sheet.popoverPresentationController.sourceView = host.view;
    sheet.popoverPresentationController.sourceRect = CGRectMake(CGRectGetMidX(host.view.bounds), CGRectGetMaxY(host.view.bounds) - 1, 1, 1);
    [host presentViewController:sheet animated:YES completion:nil];
    return 1;
}
