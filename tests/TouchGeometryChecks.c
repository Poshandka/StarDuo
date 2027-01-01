// Compile with NativeUI and the reconstructed dm/host headers on macOS.
#include "TouchGeometry.h"
#include <assert.h>
#include <stdio.h>

static void check(CGSize size, double scale) {
    CGRect pane=CGRectMake(0,floor(size.height/2),size.width,ceil(size.height/2));
    dm_companion_surface_layout s=dm_companion_surface_make(pane.size,4);
    CGRect left=CGRectOffset(s.left,0,pane.origin.y),right=CGRectOffset(s.right,0,pane.origin.y);
    dm_companion_pad_layout p=starduo_dual_pad(dm_companion_pad_geometry_regions(size,scale,left,right),scale);
    assert(p.left.size.height>0 && !p.primary_only && p.right_r>0 && p.dpad_r>0);
    for(int side=0;side<2;side++){
        CGRect rail=side?right:left;
        CGRect buttons[]={
            dm_companion_pad_disc(p.shoulder[2*side],1.35*p.shoulder_r),
            dm_companion_pad_disc(p.shoulder[2*side+1],1.35*p.shoulder_r),
            side?dm_companion_pad_face_box(p,p.face_grab):dm_companion_pad_disc(p.stick,p.stick_grab*p.stick_r),
            dm_companion_pad_menu_hit(p,side),
            dm_companion_pad_disc(p.click[side],1.35*p.click_r),
            side?dm_companion_pad_disc(p.right_stick,1.4*p.right_r):dm_companion_pad_disc(p.dpad,1.3*p.dpad_r),
            dm_companion_pad_disc(p.swap,14)
        };
        for(int i=0;i<(side?6:7);i++){
            if(!CGRectContainsRect(rail,buttons[i])){
                fprintf(stderr,"%.0f x %.0f @%.2f outside rail %d at %d\n",size.width,size.height,scale,side,i);
                assert(0);
            }
            for(int j=0;j<i;j++){
                if(CGRectIntersectsRect(buttons[i],buttons[j])){
                    fprintf(stderr,"%.0f x %.0f @%.2f overlap in rail %d at %d and %d\n",size.width,size.height,scale,side,i,j);
                    assert(0);
                }
            }
        }
    }
}

int main(void) {
    CGSize screens[]={{744,1133},{768,1024},{810,1080},{820,1180},{834,1210},{1024,1366},{640,860},{540,720},{390,844}};
    int count=0;
    for(unsigned i=0;i<sizeof screens/sizeof *screens;i++)for(int scale=65;scale<=135;scale+=5){
        check(screens[i],scale/100.0);
        count++;
    }
    printf("Passed %d portrait layouts\n",count);
}
