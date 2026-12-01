#import <Foundation/Foundation.h>
#import <ImageIO/ImageIO.h>
#import <CoreGraphics/CoreGraphics.h>
#import <math.h>

extern void starduo_native_image(const char *,const void *,int,int,int64_t);

// Read the installed author's image only when its details are opened. The
// thumbnail is transient and never creates another copy in the app container.
CGImageRef starduo_create_mod_preview(const char *path,int crop){
    if(!path)return NULL;
    NSURL *url=[NSURL fileURLWithPath:[NSString stringWithUTF8String:path]];
    CGImageSourceRef source=CGImageSourceCreateWithURL((__bridge CFURLRef)url,(__bridge CFDictionaryRef)@{(__bridge id)kCGImageSourceShouldCache:@NO});
    if(!source)return NULL;
    NSDictionary *properties=CFBridgingRelease(CGImageSourceCopyPropertiesAtIndex(source,0,NULL));
    double w=[properties[(__bridge id)kCGImagePropertyPixelWidth] doubleValue],h=[properties[(__bridge id)kCGImagePropertyPixelHeight] doubleValue];
    if(w<1||h<1||w*h>16000000){CFRelease(source);return NULL;}
    CGSize rect=crop==1?CGSizeMake(64,64):crop==2?CGSizeMake(48,96):CGSizeZero;
    double multiple=crop?MIN(1,768/MAX(w,h)):MIN(1,MIN(480/w,320/h));
    NSDictionary *options=@{(__bridge id)kCGImageSourceCreateThumbnailFromImageAlways:@YES,
        (__bridge id)kCGImageSourceCreateThumbnailWithTransform:@YES,
        (__bridge id)kCGImageSourceThumbnailMaxPixelSize:@(MAX(1,ceil(MAX(w,h)*multiple)))};
    CGImageRef image=CGImageSourceCreateThumbnailAtIndex(source,0,(__bridge CFDictionaryRef)options);
    CFRelease(source);
    if(!image||!crop)return image;
    double scale=CGImageGetWidth(image)/w;
    CGRect area=CGRectMake(0,0,MIN(CGImageGetWidth(image),MAX(1,round(rect.width*scale))),MIN(CGImageGetHeight(image),MAX(1,round(rect.height*scale))));
    CGImageRef part=CGImageCreateWithImageInRect(image,area);CGImageRelease(image);return part;
}
void starduo_supply_mod_preview(const char *raw,const char *path,int crop){
    NSString *key=[NSString stringWithUTF8String:raw],*file=[NSString stringWithUTF8String:path];
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY,0),^{
        CGImageRef image=starduo_create_mod_preview(file.fileSystemRepresentation,crop);
        size_t w=image?CGImageGetWidth(image):1,h=image?CGImageGetHeight(image):1;
        NSMutableData *pixels=[NSMutableData dataWithLength:w*h*4];
        if(image){
            CGColorSpaceRef space=CGColorSpaceCreateDeviceRGB();
            CGContextRef ctx=CGBitmapContextCreate(pixels.mutableBytes,w,h,8,4*w,space,kCGBitmapByteOrder32Big|kCGImageAlphaPremultipliedLast);
            if(ctx){CGContextDrawImage(ctx,CGRectMake(0,0,w,h),image);CGContextRelease(ctx);}
            CGColorSpaceRelease(space);CGImageRelease(image);
        }
        dispatch_async(dispatch_get_main_queue(),^{starduo_native_image(key.UTF8String,pixels.bytes,(int)w,(int)h,0);});
    });
}
