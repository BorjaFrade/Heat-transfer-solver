#include <STEPCAFControl_Reader.hxx>
#include <XCAFApp_Application.hxx>
int main(int argc,char** argv){
 Handle(TDocStd_Document) doc;
 XCAFApp_Application::GetApplication()->NewDocument("MDTV-XCAF",doc);
 STEPCAFControl_Reader reader;
 return argc!=2 || reader.ReadFile(argv[1])!=IFSelect_RetDone || !reader.Transfer(doc);
}
