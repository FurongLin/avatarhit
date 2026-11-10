from pathlib import Path
work=Path(__file__).resolve().parent
root=work.parents[1]
project=root/'Assembly-CSharp.csproj'
source=project.read_text(encoding='utf-8-sig')
target='Assets\\script\\StudyDashboardReport.cs'
if target not in source:
    (work/'Assembly-CSharp.generated.before.csproj.txt').write_text(source,encoding='utf-8')
    anchor='<Compile Include="Assets\\script\\UserStudy.cs" />'
    assert source.count(anchor)==1
    project.write_text(source.replace(anchor,anchor+'\n    <Compile Include="'+target+'" />'),encoding='utf-8-sig')
    print('Added new runtime source to the generated Unity project for compilation.')
else:
    print('Generated project already includes the new runtime source.')
