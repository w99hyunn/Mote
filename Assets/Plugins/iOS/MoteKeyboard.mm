#import <UIKit/UIKit.h>
extern "C" UIView *UnityGetGLView(void);

typedef void (*MoteKeyboardCallback)(float);

extern "C" void MoteObserveKeyboard(MoteKeyboardCallback callback)
{
    static id frameObserver;
    static id hideObserver;
    dispatch_async(dispatch_get_main_queue(), ^{
        NSNotificationCenter *center = NSNotificationCenter.defaultCenter;
        if (frameObserver) [center removeObserver:frameObserver];
        if (hideObserver) [center removeObserver:hideObserver];
        frameObserver = [center addObserverForName:UIKeyboardDidChangeFrameNotification object:nil queue:NSOperationQueue.mainQueue usingBlock:^(NSNotification *note) {
            UIView *view = UnityGetGLView();
            if (!view.window || CGRectGetHeight(view.bounds) <= 0) { callback(0); return; }
            CGRect frame = [note.userInfo[UIKeyboardFrameEndUserInfoKey] CGRectValue];
            CGRect local = [view convertRect:frame fromCoordinateSpace:view.window.screen.coordinateSpace];
            CGRect overlap = CGRectIntersection(view.bounds, local);
            callback(CGRectIsEmpty(overlap) ? 0 : (CGRectGetMaxY(view.bounds) - CGRectGetMinY(overlap)) / CGRectGetHeight(view.bounds));
        }];
        hideObserver = [center addObserverForName:UIKeyboardDidHideNotification object:nil queue:NSOperationQueue.mainQueue usingBlock:^(NSNotification *note) { callback(0); }];
    });
}
